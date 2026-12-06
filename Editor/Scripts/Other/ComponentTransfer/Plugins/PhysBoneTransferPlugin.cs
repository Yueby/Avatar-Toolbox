using System.Collections.Generic;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.PhysBone.Components;
using Yueby.Core.Utils;

namespace YuebyAvatarTools.ComponentTransfer.Editor.Plugins
{
    /// <summary>
    /// PhysBone转移插件
    /// </summary>
    public class PhysBoneTransferPlugin : ComponentTransferBase
    {
        public override string Name => "PhysBone转移";
        public override string Description => "转移VRCPhysBone和VRCPhysBoneCollider组件";

        private bool _transferPhysBone = true;
        private bool _transferPhysBoneCollider = true;
        private const string ParamsOnlyKey = "ComponentTransfer.PhysBone.ParamsOnly";
        private const string TransferPhysBoneKey = "ComponentTransfer.PhysBone.TransferPhysBone";
        private const string TransferColliderKey = "ComponentTransfer.PhysBone.TransferCollider";
        private const string CompensateFrameKey = "ComponentTransfer.PhysBone.CompensateFrame";
        private const string ProportionalKey = "ComponentTransfer.PhysBone.Proportional";
        private bool _transferParamsOnly;

        public PhysBoneTransferPlugin()
        {
            // 域重载会重置字段（曾导致参数模式/补偿开关被静默重置、完整模式误跑），全部开关经 SessionState 持久化
            _transferParamsOnly = UnityEditor.SessionState.GetBool(ParamsOnlyKey, false);
            _transferPhysBone = UnityEditor.SessionState.GetBool(TransferPhysBoneKey, true);
            _transferPhysBoneCollider = UnityEditor.SessionState.GetBool(TransferColliderKey, true);
            _compensateCreatedFrame = UnityEditor.SessionState.GetBool(CompensateFrameKey, true);
            _proportionalPlacement = UnityEditor.SessionState.GetBool(ProportionalKey, true);
        }

        public override void DrawSettings()
        {
            _transferParamsOnly = Toggle("仅转移组件参数", _transferParamsOnly, ParamsOnlyKey);

            if (_transferParamsOnly)
            {
                // 参数模式：仅同步已转移目标的 PhysBone 物理参数（不含碰撞体），其余设置不适用
                return;
            }

            _transferPhysBone = Toggle("转移PhysBone", _transferPhysBone, TransferPhysBoneKey);
            _transferPhysBoneCollider = Toggle("转移PhysBoneCollider", _transferPhysBoneCollider, TransferColliderKey);
            _compensateCreatedFrame = Toggle("位置/形状补偿", _compensateCreatedFrame, CompensateFrameKey);
            _proportionalPlacement = Toggle("比例缩放", _proportionalPlacement, ProportionalKey);
        }

        private static bool Toggle(string label, bool value, string sessionKey)
        {
            var result = UnityEditor.EditorGUILayout.Toggle(label, value);
            if (result != value)
            {
                UnityEditor.SessionState.SetBool(sessionKey, result);
            }
            return result;
        }

        public override bool ExecuteTransfer(Transform sourceRoot, Transform targetRoot)
        {
            if (!IsEnabled) return true;

            // 设置根对象
            SetRootObjects(sourceRoot, targetRoot);
            bool success = true;

            if (_transferParamsOnly)
            {
                // 参数模式：仅同步 PhysBone 物理参数到已转移的目标（不碰碰撞体、不创建任何对象）
                success &= TransferPhysBones();

                if (ShouldStopTransfer())
                {
                    YuebyLogger.LogWarning("PhysBoneTransferPlugin", "用户已停止转移");
                    return false;
                }

                return success;
            }

            if (_transferPhysBone)
            {
                success &= TransferPhysBones();
                
                // 如果用户停止了，立即返回
                if (ShouldStopTransfer())
                {
                    YuebyLogger.LogWarning("PhysBoneTransferPlugin", "用户已停止转移");
                    return false;
                }
            }

            if (_transferPhysBoneCollider)
            {
                success &= TransferPhysBoneColliders();
                
                // 如果用户停止了，立即返回
                if (ShouldStopTransfer())
                {
                    YuebyLogger.LogWarning("PhysBoneTransferPlugin", "用户已停止转移");
                    return false;
                }
            }

            return success;
        }

        public override bool CanTransfer(Transform sourceRoot, Transform targetRoot)
        {
            if (sourceRoot == null || targetRoot == null) return false;

            var physBones = sourceRoot.GetComponentsInChildren<VRCPhysBone>(true);
            var colliders = sourceRoot.GetComponentsInChildren<VRCPhysBoneColliderBase>(true);

            return physBones.Length > 0 || colliders.Length > 0;
        }

        private bool TransferPhysBones()
        {
            bool success = true;
            var skippedBones = 0;

            // 递归遍历所有子对象
            var allTransforms = SourceRoot.GetComponentsInChildren<Transform>(true);

            foreach (Transform sourceTransform in allTransforms)
            {
                // 检查是否应该停止
                if (ShouldStopTransfer())
                {
                    YuebyLogger.LogWarning("PhysBoneTransferPlugin", "转移已被用户停止");
                    return false;
                }
                
                var physBone = sourceTransform.GetComponent<VRCPhysBone>();
                if (physBone == null) continue;

                try
                {
                    var targetGo = GetOrCreateTargetObject(sourceTransform, TargetRoot, _transferParamsOnly);
                    if (targetGo == null)
                    {
                        if (_transferParamsOnly)
                        {
                            // 参数模式：宿主动骨未映射（尚未转移过），跳过
                            skippedBones++;
                            continue;
                        }

                        YuebyLogger.LogWarning("PhysBoneTransferPlugin", $"无法为目标PhysBone创建对象: {sourceTransform.name}");
                        success = false;
                        continue;
                    }

                    if (_transferParamsOnly)
                    {
                        // 参数模式：仅当宿主已有 PhysBone 组件时同步物理参数，不创建组件。
                        // 空间参数与所有引用（rootTransform/ignoreTransforms/colliders）保持目标现状
                        // ——它们是首次转移的适配成果，本模式绝不重算。
                        var existingPb = targetGo.GetComponent<VRCPhysBone>();
                        if (existingPb == null)
                        {
                            skippedBones++;
                            continue;
                        }

                        var snapRoot = existingPb.rootTransform;
                        var snapEndpoint = existingPb.endpointPosition;
                        var snapRadius = existingPb.radius;
                        var snapIgnore = existingPb.ignoreTransforms != null
                            ? new List<Transform>(existingPb.ignoreTransforms)
                            : null;
                        var snapColliders = existingPb.colliders != null
                            ? new List<VRCPhysBoneColliderBase>(existingPb.colliders)
                            : null;

                        var syncedPb = CopyComponentWithUndo<VRCPhysBone>(sourceTransform.gameObject, targetGo);
                        if (syncedPb == null)
                        {
                            YuebyLogger.LogError("PhysBoneTransferPlugin", $"复制PhysBone组件失败: {sourceTransform.name}");
                            success = false;
                            continue;
                        }

                        syncedPb.rootTransform = snapRoot;
                        syncedPb.endpointPosition = snapEndpoint;
                        syncedPb.radius = snapRadius;
                        syncedPb.ignoreTransforms = snapIgnore;
                        syncedPb.colliders = snapColliders;
                        UnityEditor.EditorUtility.SetDirty(syncedPb);
                        continue;
                    }

                    var targetPhysBone = CopyComponentWithUndo<VRCPhysBone>(sourceTransform.gameObject, targetGo);
                    if (targetPhysBone == null)
                    {
                        YuebyLogger.LogError("PhysBoneTransferPlugin", $"复制PhysBone组件失败: {sourceTransform.name}");
                        success = false;
                        continue;
                    }

                    // 处理根变换
                    if (physBone.rootTransform != null)
                    {
                        var rootTransGo = GetOrCreateTargetObject(physBone.rootTransform, TargetRoot);
                        targetPhysBone.rootTransform = rootTransGo?.transform;
                        if (rootTransGo == null)
                        {
                            YuebyLogger.LogWarning("PhysBoneTransferPlugin", $"未找到PhysBone根变换: {physBone.rootTransform.name}");
                        }
                    }

                    // 补偿PhysBone参数（endpointPosition/radius 的帧映射与比例缩放）
                    if (_compensateCreatedFrame || _proportionalPlacement)
                    {
                        CompensatePhysBoneParams(physBone, targetPhysBone);
                    }

                    // 处理碰撞器
                    if (_transferPhysBoneCollider)
                    {
                        targetPhysBone.colliders = GetColliders(physBone.colliders);
                    }
                    else
                    {
                        // 未启用碰撞器转移时清空列表，避免残留指向源层级的引用
                        targetPhysBone.colliders = new List<VRCPhysBoneColliderBase>();
                    }

                    // 处理 ignoreTransforms
                    if (physBone.ignoreTransforms != null && physBone.ignoreTransforms.Count > 0)
                    {
                        targetPhysBone.ignoreTransforms = GetIgnoreTransforms(physBone.ignoreTransforms);
                    }
                }
                catch (System.Exception e)
                {
                    YuebyLogger.LogError("PhysBoneTransferPlugin", $"转移PhysBone组件时发生错误 {sourceTransform.name}: {e.Message}");
                    success = false;
                }
            }

            if (_transferParamsOnly && skippedBones > 0)
            {
                YuebyLogger.LogInfo("PhysBoneTransferPlugin", $"参数模式: 跳过 {skippedBones} 个未映射的 PhysBone 宿主");
            }

            return success;
        }

        private bool TransferPhysBoneColliders()
        {
            // 参数模式不转移碰撞体（ExecuteTransfer 已拦截，此处为防御性守卫）
            if (_transferParamsOnly)
                return true;

            bool success = true;

            // 递归遍历所有子对象
            var allTransforms = SourceRoot.GetComponentsInChildren<Transform>(true);

            foreach (Transform sourceTransform in allTransforms)
            {
                // 检查是否应该停止
                if (ShouldStopTransfer())
                {
                    YuebyLogger.LogWarning("PhysBoneTransferPlugin", "转移已被用户停止");
                    return false;
                }
                
                var collider = sourceTransform.GetComponent<VRCPhysBoneColliderBase>();
                if (collider == null) continue;

                try
                {
                    var targetGo = GetOrCreateTargetObject(sourceTransform, TargetRoot);
                    if (targetGo == null)
                    {
                        YuebyLogger.LogWarning("PhysBoneTransferPlugin", $"无法为目标碰撞器创建对象: {sourceTransform.name}");
                        success = false;
                        continue;
                    }

                    var targetCollider = CopyComponentWithUndo<VRCPhysBoneColliderBase>(sourceTransform.gameObject, targetGo);
                    if (targetCollider == null)
                    {
                        YuebyLogger.LogError("PhysBoneTransferPlugin", $"复制碰撞器组件失败: {sourceTransform.name}");
                        success = false;
                        continue;
                    }

                    // 处理根变换
                    if (collider.rootTransform != null)
                    {
                        var rootTransGo = GetOrCreateTargetObject(collider.rootTransform, TargetRoot);
                        targetCollider.rootTransform = rootTransGo?.transform;
                        if (rootTransGo == null)
                        {
                            YuebyLogger.LogWarning("PhysBoneTransferPlugin", $"未找到碰撞器根变换: {collider.rootTransform.name}");
                        }
                    }

                    // 补偿位置/旋转/形状（源帧 → 目标帧 + 比例缩放）
                    if ((_compensateCreatedFrame || _proportionalPlacement) &&
                        collider is VRCPhysBoneCollider sourcePbCollider &&
                        targetCollider is VRCPhysBoneCollider targetPbCollider)
                    {
                        CompensateColliderTransform(sourcePbCollider, targetPbCollider);
                    }
                }
                catch (System.Exception e)
                {
                    YuebyLogger.LogError("PhysBoneTransferPlugin", $"转移碰撞器组件时发生错误 {sourceTransform.name}: {e.Message}");
                    success = false;
                }
            }

            return success;
        }

        /// <summary>
        /// 补偿碰撞体的位置/旋转/形状：将源骨骼坐标系下的偏移映射到目标骨骼坐标系，
        /// 并按区域比例缩放。同 rig 或仅根缩放不同时代价为恒等变换（SDK 自补偿）。
        /// 注意：偏移只做线性映射（旋转+缩放），不携带平移分量——偏移始终锚定目标骨骼。
        /// </summary>
        private void CompensateColliderTransform(VRCPhysBoneCollider sourceCollider, VRCPhysBoneCollider targetCollider)
        {
            if (sourceCollider == null || targetCollider == null)
                return;

            var sourceFrame = sourceCollider.rootTransform != null ? sourceCollider.rootTransform : sourceCollider.transform;
            var targetFrame = targetCollider.rootTransform != null ? targetCollider.rootTransform : targetCollider.transform;

            if (sourceFrame == null || targetFrame == null || SourceRoot == null || TargetRoot == null)
            {
                YuebyLogger.LogWarning("PhysBoneTransferPlugin", "无法补偿碰撞体变换：骨骼帧或根对象为空");
                return;
            }

            // 根变换重映射失败时帧不对应，跳过补偿
            if (sourceCollider.rootTransform != null && targetCollider.rootTransform == null)
            {
                YuebyLogger.LogWarning("PhysBoneTransferPlugin", $"跳过碰撞体补偿：根变换映射失败 {sourceCollider.name}");
                return;
            }

            // 比例缩放比（真实骨骼实时计算，自动创建骨骼继承创建时的比例）
            var ratio = _proportionalPlacement ? GetFrameRatio(sourceFrame, targetFrame) : 1f;

            if (_compensateCreatedFrame)
            {
                // 源帧局部 → 源根局部 → 世界 → 目标根局部 → 目标帧局部
                var m = targetFrame.worldToLocalMatrix
                    * TargetRoot.localToWorldMatrix
                    * SourceRoot.worldToLocalMatrix
                    * sourceFrame.localToWorldMatrix;

                // 缩放分量取行列式的立方根（近似均匀缩放比）
                var s = Mathf.Pow(Mathf.Abs(m.determinant), 1f / 3f);
                if (float.IsNaN(s) || float.IsInfinity(s) || s < 0.1f || s > 10f)
                {
                    YuebyLogger.LogWarning("PhysBoneTransferPlugin", $"跳过碰撞体补偿：缩放比异常 ({s})");
                    return;
                }

                targetCollider.position = m.MultiplyVector(sourceCollider.position) * ratio;
                targetCollider.rotation = m.rotation * sourceCollider.rotation;
                targetCollider.radius = sourceCollider.radius * s * ratio;
                targetCollider.height = sourceCollider.height * s * ratio;

                UnityEditor.EditorUtility.SetDirty(targetCollider);

                // 诊断日志：仅在实际发生显著补偿时输出
                var angle = Quaternion.Angle(Quaternion.identity, m.rotation);
                if (angle > 1f || Mathf.Abs(s - 1f) > 0.01f || Mathf.Abs(ratio - 1f) > 0.05f)
                {
                    YuebyLogger.LogInfo("PhysBoneTransferPlugin",
                        $"碰撞体补偿: {sourceCollider.name} | 帧旋转差: {angle:F1}° | 缩放比: {s:F3} | 比例: {ratio:F3}");
                }
            }
            else if (Mathf.Abs(ratio - 1f) > 0.0001f)
            {
                targetCollider.position = sourceCollider.position * ratio;
                targetCollider.radius = sourceCollider.radius * ratio;
                targetCollider.height = sourceCollider.height * ratio;

                UnityEditor.EditorUtility.SetDirty(targetCollider);

                if (Mathf.Abs(ratio - 1f) > 0.05f)
                {
                    YuebyLogger.LogInfo("PhysBoneTransferPlugin",
                        $"碰撞体比例缩放: {sourceCollider.name} | 比例: {ratio:F3}");
                }
            }
        }

        /// <summary>
        /// 补偿PhysBone的空间参数：endpointPosition 做帧映射+比例缩放，radius 做缩放比+比例缩放。
        /// endpointPosition 为零向量（自动端点）时线性映射天然为零，不受影响。
        /// </summary>
        private void CompensatePhysBoneParams(VRCPhysBone sourcePhysBone, VRCPhysBone targetPhysBone)
        {
            if (sourcePhysBone == null || targetPhysBone == null)
                return;

            var sourceFrame = sourcePhysBone.rootTransform != null ? sourcePhysBone.rootTransform : sourcePhysBone.transform;
            var targetFrame = targetPhysBone.rootTransform != null ? targetPhysBone.rootTransform : targetPhysBone.transform;

            if (sourceFrame == null || targetFrame == null || SourceRoot == null || TargetRoot == null)
            {
                YuebyLogger.LogWarning("PhysBoneTransferPlugin", "无法补偿PhysBone参数：骨骼帧或根对象为空");
                return;
            }

            // 根变换重映射失败时帧不对应，跳过补偿
            if (sourcePhysBone.rootTransform != null && targetPhysBone.rootTransform == null)
            {
                YuebyLogger.LogWarning("PhysBoneTransferPlugin", $"跳过PhysBone参数补偿：根变换映射失败 {sourcePhysBone.name}");
                return;
            }

            var ratio = _proportionalPlacement ? GetFrameRatio(sourceFrame, targetFrame) : 1f;

            if (_compensateCreatedFrame)
            {
                var m = targetFrame.worldToLocalMatrix
                    * TargetRoot.localToWorldMatrix
                    * SourceRoot.worldToLocalMatrix
                    * sourceFrame.localToWorldMatrix;

                var s = Mathf.Pow(Mathf.Abs(m.determinant), 1f / 3f);
                if (float.IsNaN(s) || float.IsInfinity(s) || s < 0.1f || s > 10f)
                {
                    YuebyLogger.LogWarning("PhysBoneTransferPlugin", $"跳过PhysBone参数补偿：缩放比异常 ({s})");
                    return;
                }

                targetPhysBone.endpointPosition = m.MultiplyVector(sourcePhysBone.endpointPosition) * ratio;
                targetPhysBone.radius = sourcePhysBone.radius * s * ratio;

                UnityEditor.EditorUtility.SetDirty(targetPhysBone);

                var angle = Quaternion.Angle(Quaternion.identity, m.rotation);
                if (angle > 1f || Mathf.Abs(s - 1f) > 0.01f || Mathf.Abs(ratio - 1f) > 0.05f)
                {
                    YuebyLogger.LogInfo("PhysBoneTransferPlugin",
                        $"PhysBone参数补偿: {sourcePhysBone.name} | 帧旋转差: {angle:F1}° | 缩放比: {s:F3} | 比例: {ratio:F3}");
                }
            }
            else if (Mathf.Abs(ratio - 1f) > 0.0001f)
            {
                targetPhysBone.endpointPosition = sourcePhysBone.endpointPosition * ratio;
                targetPhysBone.radius = sourcePhysBone.radius * ratio;

                UnityEditor.EditorUtility.SetDirty(targetPhysBone);

                if (Mathf.Abs(ratio - 1f) > 0.05f)
                {
                    YuebyLogger.LogInfo("PhysBoneTransferPlugin",
                        $"PhysBone参数比例缩放: {sourcePhysBone.name} | 比例: {ratio:F3}");
                }
            }
        }

        private List<VRCPhysBoneColliderBase> GetColliders(List<VRCPhysBoneColliderBase> colliders)
        {
            List<VRCPhysBoneColliderBase> list = new List<VRCPhysBoneColliderBase>();

            if (colliders == null) return list;

            foreach (var collider in colliders)
            {
                if (collider == null) continue;

                var targetGo = GetOrCreateTargetObject(collider.transform, TargetRoot);
                if (targetGo != null)
                {
                    var colBase = CopyComponentWithUndo<VRCPhysBoneColliderBase>(collider.gameObject, targetGo);
                    if (colBase != null)
                    {
                        if (collider.rootTransform != null)
                        {
                            var rootTransGo = GetOrCreateTargetObject(collider.rootTransform, TargetRoot);
                            colBase.rootTransform = rootTransGo?.transform;
                            if (rootTransGo == null)
                            {
                                YuebyLogger.LogWarning("PhysBoneTransferPlugin", $"未找到碰撞器根变换: {collider.rootTransform.name}");
                            }
                        }

                        // 补偿位置/旋转/形状（源帧 → 目标帧 + 比例缩放）
                        if ((_compensateCreatedFrame || _proportionalPlacement) &&
                            collider is VRCPhysBoneCollider sourcePbCollider &&
                            colBase is VRCPhysBoneCollider targetPbCollider)
                        {
                            CompensateColliderTransform(sourcePbCollider, targetPbCollider);
                        }

                        list.Add(colBase);
                    }
                    else
                    {
                        YuebyLogger.LogError("PhysBoneTransferPlugin", $"复制碰撞器组件失败: {collider.name}");
                    }
                }
                else
                {
                    YuebyLogger.LogWarning("PhysBoneTransferPlugin", $"无法为目标碰撞器引用创建对象: {collider.name}");
                }
            }

            return list;
        }

        private List<Transform> GetIgnoreTransforms(List<Transform> ignoreTransforms)
        {
            List<Transform> list = new List<Transform>();

            if (ignoreTransforms == null) return list;

            foreach (var ignoreTransform in ignoreTransforms)
            {
                if (ignoreTransform == null) continue;

                var targetGo = GetOrCreateTargetObject(ignoreTransform, TargetRoot);
                if (targetGo != null)
                {
                    list.Add(targetGo.transform);
                }
                else
                {
                    YuebyLogger.LogWarning("PhysBoneTransferPlugin", $"无法为 ignoreTransform 找到目标对象: {ignoreTransform.name}");
                }
            }

            return list;
        }
    }
}