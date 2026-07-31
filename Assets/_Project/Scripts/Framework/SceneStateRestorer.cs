using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// 场景初始状态自动索引记录与恢复组件
/// 功能：自动记录场景中所有物体的初始状态（显隐、Transform、Animator动画状态、Rigidbody物理等），
/// 并在调用 RestoreInitialState() 时快速恢复。
/// </summary>
public class SceneStateRestorer : MonoBehaviour
{
    [Header("记录设置")]
    [Tooltip("是否在 Awake 时自动记录初始状态")]
    [SerializeField] private bool recordOnAwake = true;

    [Tooltip("是否记录隐藏（Inactive）的物体")]
    [SerializeField] private bool includeInactiveObjects = true;

    [Header("恢复事件绑定")]
    public UnityEvent onBeforeRestore;
    public UnityEvent onAfterRestore;

    // 存储所有物体的快照数据
    private List<GameObjectSnapshot> snapshots = new List<GameObjectSnapshot>();

    // 存储初始场景物体集合，用于清除运行时动态生成的物体
    private HashSet<GameObject> initialGameObjects = new HashSet<GameObject>();

    // 状态标志
    private bool isStateRecorded = false;

    [System.Serializable]
    private class GameObjectSnapshot
    {
        public GameObject gameObject;
        public bool activeSelf;

        // Transform 状态
        public Vector3 localPosition;
        public Quaternion localRotation;
        public Vector3 localScale;
        public Transform parent;

        // 组件状态记录 (MeshRenderer, Collider, Behaviour等)
        public List<ComponentEnableSnapshot> componentStates = new List<ComponentEnableSnapshot>();

        // Animator 状态
        public bool hasAnimator;
        public bool animatorEnabled;
        public List<AnimatorLayerSnapshot> animatorLayers = new List<AnimatorLayerSnapshot>();
        public List<AnimatorParamSnapshot> animatorParams = new List<AnimatorParamSnapshot>();

        // Legacy Animation 状态
        public bool hasLegacyAnimation;
        public bool legacyAnimEnabled;
        public List<LegacyAnimSnapshot> legacyStates = new List<LegacyAnimSnapshot>();

        // Rigidbody 状态（物理重置支持）
        public bool hasRigidbody;
        public bool isKinematic;
        public Vector3 velocity;
        public Vector3 angularVelocity;
    }

    [System.Serializable]
    private struct ComponentEnableSnapshot
    {
        public Component component;
        public bool enabled;
    }

    [System.Serializable]
    private struct AnimatorLayerSnapshot
    {
        public int layerIndex;
        public int stateHash;
        public float normalizedTime;
    }

    [System.Serializable]
    private struct AnimatorParamSnapshot
    {
        public string paramName;
        public AnimatorControllerParameterType paramType;
        public float floatVal;
        public int intVal;
        public bool boolVal;
    }

    [System.Serializable]
    private struct LegacyAnimSnapshot
    {
        public string clipName;
        public float time;
        public bool enabled;
    }

    private void Awake()
    {
        if (recordOnAwake)
        {
            RecordInitialState();
        }
    }

    /// <summary>
    /// 自动索引并记录当前场景所有物体的初始状态
    /// </summary>
    [ContextMenu("Record Initial State Now")]
    public void RecordInitialState()
    {
        snapshots.Clear();
        initialGameObjects.Clear();

        // 递归获取场景根节点下的所有 Transform（确保包含隐藏的根节点物体）
        List<Transform> allTransforms = new List<Transform>();
        UnityEngine.SceneManagement.Scene activeScene = gameObject.scene;
        if (activeScene.isLoaded)
        {
            GameObject[] rootObjects = activeScene.GetRootGameObjects();
            foreach (GameObject root in rootObjects)
            {
                Transform[] transforms = root.GetComponentsInChildren<Transform>(includeInactiveObjects);
                allTransforms.AddRange(transforms);
            }
        }
        else
        {
            allTransforms.AddRange(FindObjectsOfType<Transform>(includeInactiveObjects));
        }

        foreach (Transform tf in allTransforms)
        {
            if (tf == null) continue;
            GameObject go = tf.gameObject;

            if (!initialGameObjects.Add(go)) continue; // 避免重复记录

            GameObjectSnapshot snapshot = new GameObjectSnapshot();
            snapshot.gameObject = go;
            snapshot.activeSelf = go.activeSelf;

            // 记录 Transform
            snapshot.localPosition = tf.localPosition;
            snapshot.localRotation = tf.localRotation;
            snapshot.localScale = tf.localScale;
            snapshot.parent = tf.parent;

            // 记录组件启用状态 (Renderer, Collider, Behaviour等)
            Component[] components = go.GetComponents<Component>();
            foreach (Component comp in components)
            {
                if (comp == null) continue;

                if (comp is Behaviour behaviour)
                {
                    snapshot.componentStates.Add(new ComponentEnableSnapshot { component = behaviour, enabled = behaviour.enabled });
                }
                else if (comp is Renderer renderer)
                {
                    snapshot.componentStates.Add(new ComponentEnableSnapshot { component = renderer, enabled = renderer.enabled });
                }
                else if (comp is Collider collider)
                {
                    snapshot.componentStates.Add(new ComponentEnableSnapshot { component = collider, enabled = collider.enabled });
                }
            }

            // 记录 Animator 状态
            Animator animator = go.GetComponent<Animator>();
            if (animator != null)
            {
                snapshot.hasAnimator = true;
                snapshot.animatorEnabled = animator.enabled;

                if (animator.runtimeAnimatorController != null)
                {
                    // 记录各个 Layer 的播放状态和进度
                    for (int i = 0; i < animator.layerCount; i++)
                    {
                        AnimatorStateInfo stateInfo = animator.GetCurrentAnimatorStateInfo(i);
                        snapshot.animatorLayers.Add(new AnimatorLayerSnapshot
                        {
                            layerIndex = i,
                            stateHash = stateInfo.fullPathHash,
                            normalizedTime = stateInfo.normalizedTime
                        });
                    }

                    // 记录所有 Parameter 参数
                    foreach (var param in animator.parameters)
                    {
                        if (animator.IsParameterControlledByCurve(param.nameHash)) continue;

                        AnimatorParamSnapshot pSnap = new AnimatorParamSnapshot
                        {
                            paramName = param.name,
                            paramType = param.type
                        };

                        switch (param.type)
                        {
                            case AnimatorControllerParameterType.Float:
                                pSnap.floatVal = animator.GetFloat(param.name);
                                break;
                            case AnimatorControllerParameterType.Int:
                                pSnap.intVal = animator.GetInteger(param.name);
                                break;
                            case AnimatorControllerParameterType.Bool:
                                pSnap.boolVal = animator.GetBool(param.name);
                                break;
                        }

                        snapshot.animatorParams.Add(pSnap);
                    }
                }
            }

            // 记录 Legacy Animation 组件
            Animation legacyAnim = go.GetComponent<Animation>();
            if (legacyAnim != null)
            {
                snapshot.hasLegacyAnimation = true;
                snapshot.legacyAnimEnabled = legacyAnim.enabled;

                foreach (AnimationState state in legacyAnim)
                {
                    snapshot.legacyStates.Add(new LegacyAnimSnapshot
                    {
                        clipName = state.name,
                        time = state.time,
                        enabled = state.enabled
                    });
                }
            }

            // 记录 Rigidbody 物理状态
            Rigidbody rb = go.GetComponent<Rigidbody>();
            if (rb != null)
            {
                snapshot.hasRigidbody = true;
                snapshot.isKinematic = rb.isKinematic;
                snapshot.velocity = rb.linearVelocity;
                snapshot.angularVelocity = rb.angularVelocity;
            }

            snapshots.Add(snapshot);
        }

        isStateRecorded = true;
        Debug.Log($"[SceneStateRestorer] 已成功索引并记录场景中 {snapshots.Count} 个物体的初始状态。");
    }

    /// <summary>
    /// 恢复场景至记录的初始状态（可在 UI Button 的 OnClick 中直接挂载）
    /// </summary>
    [ContextMenu("Restore Initial State Now")]
    public void RestoreInitialState()
    {
        if (!isStateRecorded)
        {
            Debug.LogWarning("[SceneStateRestorer] 未找到已记录的初始状态数据，无法恢复！");
            return;
        }

        onBeforeRestore?.Invoke();

        // 步骤 0：清理运行时动态例化的新物体（不在初始记录中的物体）
        UnityEngine.SceneManagement.Scene activeScene = gameObject.scene;
        if (activeScene.isLoaded)
        {
            GameObject[] rootObjects = activeScene.GetRootGameObjects();
            foreach (GameObject root in rootObjects)
            {
                Transform[] currentTransforms = root.GetComponentsInChildren<Transform>(true);
                foreach (Transform tf in currentTransforms)
                {
                    if (tf == null) continue;
                    GameObject currentGo = tf.gameObject;

                    // 如果该物体不在初始记录集中，且不是 Restorer 自身，予以销毁
                    if (!initialGameObjects.Contains(currentGo) && currentGo != gameObject)
                    {
                        Destroy(currentGo);
                    }
                }
            }
        }

        // 第一步：恢复所有物体的 Transform 位置、父子关系、显隐状态以及组件启用状态
        foreach (var snapshot in snapshots)
        {
            if (snapshot.gameObject == null) continue;

            Transform tf = snapshot.gameObject.transform;

            // 还原 Hierarchy 层级及 Transform
            if (tf.parent != snapshot.parent)
            {
                tf.SetParent(snapshot.parent, false);
            }

            tf.localPosition = snapshot.localPosition;
            tf.localRotation = snapshot.localRotation;
            tf.localScale = snapshot.localScale;

            // 还原 GameObject 显隐状态
            if (snapshot.gameObject.activeSelf != snapshot.activeSelf)
            {
                snapshot.gameObject.SetActive(snapshot.activeSelf);
            }

            // 还原各组件启用状态 (MeshRenderer, Collider, MonoBehaviours 等)
            foreach (var compSnap in snapshot.componentStates)
            {
                if (compSnap.component == null) continue;

                if (compSnap.component is Behaviour behaviour)
                {
                    behaviour.enabled = compSnap.enabled;
                }
                else if (compSnap.component is Renderer renderer)
                {
                    renderer.enabled = compSnap.enabled;
                }
                else if (compSnap.component is Collider collider)
                {
                    collider.enabled = compSnap.enabled;
                }
            }
        }

        // 第二步：恢复物理 Rigidbody 和动画 Animation/Animator 状态
        foreach (var snapshot in snapshots)
        {
            if (snapshot.gameObject == null) continue;

            // 恢复 Rigidbody
            if (snapshot.hasRigidbody)
            {
                Rigidbody rb = snapshot.gameObject.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    rb.isKinematic = snapshot.isKinematic;
                    rb.linearVelocity = snapshot.velocity;
                    rb.angularVelocity = snapshot.angularVelocity;
                }
            }

            // 恢复 Animator
            if (snapshot.hasAnimator)
            {
                Animator animator = snapshot.gameObject.GetComponent<Animator>();
                if (animator != null)
                {
                    animator.enabled = snapshot.animatorEnabled;

                    if (animator.enabled && animator.runtimeAnimatorController != null)
                    {
                        // 强制 Rebind 重置 Animator 内部动画管线
                        animator.Rebind();

                        // 还原 Animator 参数
                        foreach (var param in snapshot.animatorParams)
                        {
                            switch (param.paramType)
                            {
                                case AnimatorControllerParameterType.Float:
                                    animator.SetFloat(param.paramName, param.floatVal);
                                    break;
                                case AnimatorControllerParameterType.Int:
                                    animator.SetInteger(param.paramName, param.intVal);
                                    break;
                                case AnimatorControllerParameterType.Bool:
                                    animator.SetBool(param.paramName, param.boolVal);
                                    break;
                                case AnimatorControllerParameterType.Trigger:
                                    animator.ResetTrigger(param.paramName);
                                    break;
                            }
                        }

                        // 还原 Animator 动画播放层级与进度
                        foreach (var layer in snapshot.animatorLayers)
                        {
                            animator.Play(layer.stateHash, layer.layerIndex, layer.normalizedTime);
                        }

                        // 强制更新当前帧动画以立即生效
                        animator.Update(0f);
                    }
                }
            }

            // 恢复 Legacy Animation
            if (snapshot.hasLegacyAnimation)
            {
                Animation legacyAnim = snapshot.gameObject.GetComponent<Animation>();
                if (legacyAnim != null)
                {
                    legacyAnim.enabled = snapshot.legacyAnimEnabled;

                    foreach (var animSnap in snapshot.legacyStates)
                    {
                        AnimationState state = legacyAnim[animSnap.clipName];
                        if (state != null)
                        {
                            state.time = animSnap.time;
                            state.enabled = animSnap.enabled;
                        }
                    }
                    legacyAnim.Sample(); // 采样使动画立刻渲染到对应帧
                }
            }
        }

        onAfterRestore?.Invoke();
        Debug.Log("[SceneStateRestorer] 场景已成功恢复至初始状态。");
    }

    /// <summary>
    /// 提供在运行时重新设定“当前状态为新初始状态”的公开 API
    /// </summary>
    public void OverwriteInitialState()
    {
        RecordInitialState();
    }
}