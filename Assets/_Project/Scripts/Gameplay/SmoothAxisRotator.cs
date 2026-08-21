using UnityEngine;

namespace VisualUtils
{
    /// <summary>
    /// 平滑轴向旋转控制器 (Smooth Axis Rotator) - 修复版
    /// 允许物体围绕单个指定轴进行平滑旋转，带有开启/关闭时的减速与加速缓冲。
    /// 彻底修复停止无效、角度无限二次叠加的 Bug。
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
        private float speedVelocity = 0f; // Mathf.SmoothDamp 内部使用的速度引用

        // C# 内部独立维护的累计旋转角度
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

        /// <summary>
        /// 获取当前平滑插值后的实际旋转速度（度/秒）
        /// </summary>
        public float CurrentSpeed => currentSpeed;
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
        /// 使用 LateUpdate 确保在 Animator 评估写入之后执行
        /// </summary>
        private void LateUpdate()
        {
            // 1. 确定当前帧期望的目标速度（开启为 targetSpeed，关闭为 0）
            float desiredSpeed = isRotating ? targetSpeed : 0f;

            // 2. 使用 SmoothDamp 平滑过渡到期望速度，实现加速和减速的缓冲效果
            currentSpeed = Mathf.SmoothDamp(currentSpeed, desiredSpeed, ref speedVelocity, smoothTime);

            // 3. 计算当帧旋转增量 (Delta Angle)
            float deltaAngle = currentSpeed * Time.deltaTime;

            if (Mathf.Abs(deltaAngle) > 0.00001f)
            {
                accumulatedAngle += deltaAngle;
                accumulatedAngle %= 360f;
            }

            // 4. 执行旋转应用
            if (animatorOverridesRotation)
            {
                // 模式 A：Animator 每一帧都重置了 localRotation 的情况
                // 使用累计角度总值作用于 Animator 当帧重置后的 transform 上
                if (!Mathf.Approximately(accumulatedAngle, 0f))
                {
                    Quaternion totalRotation = Quaternion.AngleAxis(accumulatedAngle, GetAxisVector(axis));
                    if (space == Space.Self)
                    {
                        transform.localRotation = transform.localRotation * totalRotation;
                    }
                    else
                    {
                        transform.rotation = totalRotation * transform.rotation;
                    }
                }
            }
            else
            {
                // 模式 B（通用推荐）：基于当帧增量 (deltaAngle) 进行旋转
                // 当 currentSpeed 为 0 时，deltaAngle 为 0，物体精准停止在当前角度！
                if (Mathf.Abs(deltaAngle) > 0.00001f)
                {
                    Vector3 axisVector = GetAxisVector(axis);
                    if (space == Space.Self)
                    {
                        transform.Rotate(axisVector, deltaAngle, Space.Self);
                    }
                    else
                    {
                        transform.Rotate(axisVector, deltaAngle, Space.World);
                    }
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
        /// 立即停止旋转（无缓冲，瞬间归零速度）
        /// </summary>
        public void StopImmediately()
        {
            isRotating = false;
            currentSpeed = 0f;
            speedVelocity = 0f;
        }

        /// <summary>
        /// 重置累积的旋转角度
        /// </summary>
        public void ResetAccumulatedAngle()
        {
            accumulatedAngle = 0f;
        }

        /// <summary>
        /// 设置目标旋转速度（度/秒）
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
