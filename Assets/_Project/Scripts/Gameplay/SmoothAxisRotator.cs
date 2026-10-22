using UnityEngine;

namespace VisualUtils
{
    /// <summary>
    /// 平滑轴向旋转控制器 (Smooth Axis Rotator) - 终极修复版
    /// 修复了长时间运行后 SmoothDamp 导致 NaN 无法启动的问题。
    /// 修复了带旋转关键帧的 Animator 无法彻底停止的问题（强制代码夺权）。
    /// </summary>
    [AddComponentMenu("Transform/Smooth Axis Rotator")]
    public class SmoothAxisRotator : MonoBehaviour
    {
        public enum RotationAxis
        {
            X,
            Y,
            Z
        }

        [Header("旋转方向与轴向")]
        [Tooltip("选择围绕旋转的轴向")]
        [SerializeField] private RotationAxis axis = RotationAxis.Y;

        [Tooltip("目标旋转速度（度/秒），可为正数或负数")]
        [SerializeField] private float targetSpeed = 90f;

        [Tooltip("旋转参考坐标系（自身坐标系 Self / 世界坐标系 World）")]
        [SerializeField] private Space space = Space.Self;

        [Header("平滑与缓冲设置")]
        [Tooltip("达到目标速度或完全停止所需的时间（秒）。数值越大缓入缓出越平缓")]
        [SerializeField] private float smoothTime = 0.5f;

        [Header("Animator 兼容设置")]
        [Tooltip("如果 Animator 每一帧都对该对象的 Rotation 进行了强制 K 帧覆盖，请勾选此项；若 Animator 未对 Rotation 加帧，请勿勾选。")]
        [SerializeField] private bool animatorOverridesRotation = false;

        [Header("初始状态")]
        [Tooltip("组件加载或启用时是否自动开启旋转")]
        [SerializeField] private bool rotateOnStart = true;

        private bool isRotating = false;
        private float currentSpeed = 0f;
        private float speedVelocity = 0f;

        private float accumulatedAngle = 0f;

        // 【新增】用于记录物体最开始始的旋转状态，用于强制覆盖动画师的关键帧
        private Quaternion initialLocalRotation;
        private bool hasInitialRotation;

        #region 公开属性 (Properties)
        public bool IsRotating => isRotating;
        public bool IsFullyStopped => Mathf.Approximately(currentSpeed, 0f) && !isRotating;
        public float TargetSpeed { get => targetSpeed; set => targetSpeed = value; }
        public RotationAxis Axis { get => axis; set => axis = value; }
        public Space RotationSpace { get => space; set => space = value; }
        public float AccumulatedAngle => accumulatedAngle;
        public float CurrentSpeed => currentSpeed;
        #endregion

        private void Awake()
        {
            isRotating = rotateOnStart;
            // 【核心修复 2】在动画器开始作妖之前，记录下物体最干净的初始局部旋转
            CaptureInitialRotation();
        }

        private void OnEnable()
        {
            if (rotateOnStart)
            {
                isRotating = true;
            }
        }

        private void LateUpdate()
        {
            float desiredSpeed = isRotating ? targetSpeed : 0f;

            // 【核心修复 1】防 NaN 溢出机制。当处于停止状态且速度已经极小时，直接掐断，防止无限逼近导致的浮点崩溃
            if (!isRotating && Mathf.Abs(currentSpeed) < 0.001f)
            {
                currentSpeed = 0f;
                speedVelocity = 0f;
            }
            else
            {
                currentSpeed = Mathf.SmoothDamp(currentSpeed, desiredSpeed, ref speedVelocity, smoothTime);
            }

            float deltaAngle = currentSpeed * Time.deltaTime;

            if (Mathf.Abs(deltaAngle) > 0.00001f)
            {
                accumulatedAngle += deltaAngle;
                accumulatedAngle %= 360f;
            }

            if (animatorOverridesRotation)
            {
                // 模式 A：强制代码夺权模式
                // 无论 Animator 这一帧把物体转成了什么鬼样子，直接用 initialLocalRotation 把它重置回去

                if (space == Space.Self)
                {
                    Quaternion totalRotation = Quaternion.AngleAxis(accumulatedAngle, GetAxisVector(axis));
                    transform.localRotation = initialLocalRotation * totalRotation;
                }
                else
                {
                    // 如果是世界坐标系，先重置回初始干净状态，再叠加世界旋转
                    transform.localRotation = initialLocalRotation;
                    transform.Rotate(GetAxisVector(axis), accumulatedAngle, Space.World);
                }
            }
            else
            {
                // 模式 B：常规增量模式
                if (Mathf.Abs(deltaAngle) > 0.00001f)
                {
                    Vector3 axisVector = GetAxisVector(axis);
                    transform.Rotate(axisVector, deltaAngle, space);
                }
            }
        }

        public void StartRotation() { isRotating = true; }

        public void StopRotation() { isRotating = false; }

        public void ToggleRotation() { isRotating = !isRotating; }

        public void SetRotating(bool active) { isRotating = active; }

        public void StopImmediately()
        {
            isRotating = false;
            currentSpeed = 0f;
            speedVelocity = 0f;
        }

        public void ResetAccumulatedAngle() { accumulatedAngle = 0f; }

        public void ResetRotation()
        {
            CaptureInitialRotation();
            StopImmediately();
            accumulatedAngle = 0f;
            transform.localRotation = initialLocalRotation;
        }

        public void CaptureInitialRotation()
        {
            if (hasInitialRotation) return;
            initialLocalRotation = transform.localRotation;
            hasInitialRotation = true;
        }

        public void SetTargetSpeed(float speed) { targetSpeed = speed; }

        /// <summary>
        /// 手动定位流程时还原主轴状态：直接对齐转速，清除上一工步的加减速惯性。
        /// 不修改旋转角度；模型姿态由对应 Animator 的起始帧或检查点负责。
        /// </summary>
        public void RestoreMotionState(float speed, bool rotating)
        {
            targetSpeed = speed;
            isRotating = rotating;
            currentSpeed = rotating ? speed : 0f;
            speedVelocity = 0f;
        }

        private Vector3 GetAxisVector(RotationAxis selectedAxis)
        {
            switch (selectedAxis)
            {
                case RotationAxis.X: return Vector3.right;
                case RotationAxis.Y: return Vector3.up;
                case RotationAxis.Z: return Vector3.forward;
                default: return Vector3.up;
            }
        }
    }
}
