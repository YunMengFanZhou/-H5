using UnityEngine;

namespace VisualUtils
{
    /// <summary>
    /// 平滑轴向旋转控制器 (Smooth Axis Rotator) - 强力兼容 Animator 版
    /// 允许物体围绕单个指定轴进行平滑旋转，带有开启/关闭时的减速与加速缓冲。
    /// 【纯代码解决 Animator 冲突】：采用 LateUpdate + 内部独立角度累加算法，完美解决 Animator 每一帧重置旋转导致的卡顿与抖动。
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

        [Header("初始状态")]
        [Tooltip("组件加载或启用时是否自动开启旋转")]
        [SerializeField] private bool rotateOnStart = true;

        private bool isRotating = false;
        private float currentSpeed = 0f;
        private float speedVelocity = 0f; // Mathf.SmoothDamp 内部使用的速度引用

        // 关键核心：C# 内部独立维护的累计旋转角度，不依赖 transform.rotation 易被 Animator 擦除的当帧值
        private float accumulatedAngle = 0f;

        #region 公开属性 (Properties)
        /// <summary>
        /// 当前是否处于开启旋转状态（注意：关闭过程中由于缓冲存在，可能仍在减速旋转）
        /// </summary>
        public bool IsRotating => isRotating;

        /// <summary>
        /// 当前旋转速度是否已完全归零
        /// </summary>
        public bool IsFullyStopped => Mathf.Approximately(currentSpeed, 0f) && !isRotating;

        /// <summary>
        /// 目标旋转速度（度/秒）
        /// </summary>
        public float TargetSpeed
        {
            get => targetSpeed;
            set => targetSpeed = value;
        }

        /// <summary>
        /// 当前旋转轴
        /// </summary>
        public RotationAxis Axis
        {
            get => axis;
            set => axis = value;
        }

        /// <summary>
        /// 当前旋转参考空间 (Self / World)
        /// </summary>
        public Space RotationSpace
        {
            get => space;
            set => space = value;
        }

        /// <summary>
        /// 获取当前独立累加的旋转角度（度）
        /// </summary>
        public float AccumulatedAngle => accumulatedAngle;
        #endregion

        private void Awake()
        {
            isRotating = rotateOnStart;
        }

        private void OnEnable()
        {
            if (rotateOnStart)
            {
                isRotating = true;
            }
        }

        /// <summary>
        /// 使用 LateUpdate 确保在 Animator 评估写入之后执行，并通过独立角度累加彻底解决抖动问题
        /// </summary>
        private void LateUpdate()
        {
            // 1. 确定当前帧期望的目标速度（开启为 targetSpeed，关闭为 0）
            float desiredSpeed = isRotating ? targetSpeed : 0f;

            // 2. 使用 SmoothDamp 平滑过渡到期望速度，实现加速和减速的缓冲效果
            currentSpeed = Mathf.SmoothDamp(currentSpeed, desiredSpeed, ref speedVelocity, smoothTime);

            // 3. 独立计算并累加旋转角度（独立于 Animator 的帧覆盖）
            if (Mathf.Abs(currentSpeed) > 0.0001f || Mathf.Abs(speedVelocity) > 0.0001f)
            {
                accumulatedAngle += currentSpeed * Time.deltaTime;
                // 保持角度在 -360 到 360 度之间，防止浮点数精度溢出
                accumulatedAngle %= 360f;
            }

            // 4. 当存在累加角度时，将四元数叠加到 Animator 评估后的 transform 上
            if (!Mathf.Approximately(accumulatedAngle, 0f))
            {
                Quaternion deltaRotation = Quaternion.AngleAxis(accumulatedAngle, GetAxisVector(axis));

                if (space == Space.Self)
                {
                    // 在 Animator 本帧强行设定的 localRotation 基础上，乘上 C# 独立计算的累计旋转四元数
                    transform.localRotation = transform.localRotation * deltaRotation;
                }
                else
                {
                    // 世界坐标系下在 Animator 本帧 rotation 基础上叠加
                    transform.rotation = deltaRotation * transform.rotation;
                }
            }
        }

        /// <summary>
        /// 开启旋转（带平滑加速缓冲）
        /// </summary>
        public void StartRotation()
        {
            isRotating = true;
        }

        /// <summary>
        /// 关闭旋转（带平滑减速缓冲）
        /// </summary>
        public void StopRotation()
        {
            isRotating = false;
        }

        /// <summary>
        /// 切换旋转状态（开启 -> 关闭 / 关闭 -> 开启）
        /// </summary>
        public void ToggleRotation()
        {
            isRotating = !isRotating;
        }

        /// <summary>
        /// 设置旋转状态
        /// </summary>
        /// <param name="active">True 为开启，False 为关闭</param>
        public void SetRotating(bool active)
        {
            isRotating = active;
        }

        /// <summary>
        /// 立即停止旋转（无缓冲，瞬间归零）
        /// </summary>
        public void StopImmediately()
        {
            isRotating = false;
            currentSpeed = 0f;
            speedVelocity = 0f;
        }

        /// <summary>
        /// 重置累积的旋转角度（使物体瞬间恢复到当前 Animator 单独控制的角度姿态）
        /// </summary>
        public void ResetAccumulatedAngle()
        {
            accumulatedAngle = 0f;
        }

        /// <summary>
        /// 设置目标旋转速度（度/秒）
        /// 方便在 Unity UI Slider (onValueChanged) 或外部事件中进行动态绑定和调用。
        /// </summary>
        /// <param name="speed">新的目标旋转速度（度/秒）</param>
        public void SetTargetSpeed(float speed)
        {
            targetSpeed = speed;
        }

        /// <summary>
        /// 根据枚举类型获取对应的三维方向向量
        /// </summary>
        private Vector3 GetAxisVector(RotationAxis selectedAxis)
        {
            switch (selectedAxis)
            {
                case RotationAxis.X:
                    return Vector3.right;
                case RotationAxis.Y:
                    return Vector3.up;
                case RotationAxis.Z:
                    return Vector3.forward;
                default:
                    return Vector3.up;
            }
        }
    }
}