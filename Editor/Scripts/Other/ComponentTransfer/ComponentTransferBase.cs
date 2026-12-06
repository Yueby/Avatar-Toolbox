using System.Collections.Generic;
using UnityEditorInternal;
using UnityEngine;
using Yueby.Core.Utils;

namespace YuebyAvatarTools.ComponentTransfer.Editor
{
    /// <summary>
    /// 组件转移基础类
    /// 支持智能骨骼映射和跨目标决策缓存
    /// </summary>
    public abstract class ComponentTransferBase : IComponentTransferPlugin
    {
        public abstract string Name { get; }
        public abstract string Description { get; }
        public bool IsEnabled { get; set; } = true;

        // 源根对象和目标根对象
        protected Transform SourceRoot { get; private set; }
        protected Transform TargetRoot { get; private set; }

        // 缓存字典
        protected Dictionary<Transform, string> _pathCache = new Dictionary<Transform, string>();
        protected Dictionary<Transform, Transform> _targetCache = new Dictionary<Transform, Transform>();

        // 跳过决定缓存（单个目标内使用）
        protected List<Transform> _skippedBones = new List<Transform>();

        // 自动创建的对象集合（用于排除候选项）
        protected HashSet<Transform> _autoCreatedObjects = new HashSet<Transform>();

        // 骨骼映射管理器
        protected BoneMappingManager _boneMappingManager;

        // 是否启用智能骨骼映射
        protected bool _enableSmartBoneMapping = true;

        // 是否对自动创建的对象做帧映射补偿（边界骨骼）
        protected bool _compensateCreatedFrame = true;

        // 是否启用比例缩放（不同骨架比例时按比例放置）
        protected bool _proportionalPlacement = true;

        // 自动创建骨骼的比例缩放比（供链内子骨骼继承）
        private Dictionary<Transform, float> _createdBoneRatio = new Dictionary<Transform, float>();

        // 比例配准结果（Hips 锚点对 + 均匀比例系数 k，懒计算，按目标缓存）
        private Registration? _registration = null;

        // 转移是否被用户停止
        protected bool _transferStopped = false;

        // 跨目标的用户决策缓存（静态，在多个目标对象之间共享）
        protected static Dictionary<string, CrossTargetUserDecision> _crossTargetDecisions = new Dictionary<string, CrossTargetUserDecision>();

        // 构造函数
        protected ComponentTransferBase()
        {
            _boneMappingManager = new BoneMappingManager();
        }

        /// <summary>
        /// 检查转移是否应该停止
        /// </summary>
        public bool ShouldStopTransfer()
        {
            return _transferStopped;
        }

        /// <summary>
        /// 重置停止标志
        /// </summary>
        public void ResetStopFlag()
        {
            _transferStopped = false;
            _skippedBones.Clear();
            _autoCreatedObjects.Clear();
        }

        /// <summary>
        /// 清空跨目标决策缓存（静态方法，用于开始新的转移任务时）
        /// </summary>
        public static void ClearCrossTargetDecisions()
        {
            _crossTargetDecisions.Clear();
        }

        protected virtual void ClearCaches()
        {
            _pathCache.Clear();
            _targetCache.Clear();
            _createdBoneRatio.Clear();
            _registration = null;
            _boneMappingManager?.ClearManualMappings();
            ResetStopFlag();
            // 注意：不清空 _crossTargetDecisions，因为它是跨目标共享的
        }

        /// <summary>
        /// 计算区域比例缩放比（多代理共识）：
        /// P1 = 父段长比（局部量，对服装骨架的中间骨骼压缩脆弱）
        /// P2 = 根距离比（世界空间，按根缩放归一化，对压缩稳健、对场景摆放不变）
        /// 两者一致（比值 ≤ 1.5）取几何平均；分歧时信任 P2（解剖学放置）。
        /// 根缩放差异由 SDK 自补偿 + 帧映射的缩放分量处理，此处绝不引入根缩放比。
        /// </summary>
        protected float ComputeRegionRatio(Transform sourceFrame, Transform targetFrame)
        {
            const float minSegment = 0.05f;
            const float minRootDistance = 0.1f;
            const float agreeSpread = 1.5f;
            const float clampLo = 0.5f;
            const float clampHi = 1.5f;

            var sourceRootGeom = GetLossyGeom(SourceRoot);
            var targetRootGeom = GetLossyGeom(TargetRoot);

            // P1 — 父段长比
            bool p1Valid = sourceFrame != null && targetFrame != null &&
                sourceFrame != SourceRoot && targetFrame != TargetRoot &&
                sourceFrame.parent != null && targetFrame.parent != null &&
                sourceFrame.localPosition.magnitude >= minSegment &&
                targetFrame.localPosition.magnitude >= minSegment;
            var p1 = p1Valid
                ? targetFrame.localPosition.magnitude / sourceFrame.localPosition.magnitude
                : 0f;

            // P2 — 根距离比（世界空间距离，按根缩放归一化以剔除根缩放差异）
            bool p2Valid = false;
            var p2 = 0f;
            if (sourceFrame != null && targetFrame != null &&
                SourceRoot != null && TargetRoot != null &&
                sourceRootGeom > 1e-6f && targetRootGeom > 1e-6f)
            {
                var sourceDist = Vector3.Distance(sourceFrame.position, SourceRoot.position);
                var targetDist = Vector3.Distance(targetFrame.position, TargetRoot.position);
                // 用归一化距离做有效性判定，与 P2 的归一化语义一致（小体型源也能启用 P2）
                if (sourceDist / sourceRootGeom > minRootDistance && targetDist / targetRootGeom > minRootDistance)
                {
                    p2 = (targetDist / targetRootGeom) / (sourceDist / sourceRootGeom);
                    p2Valid = true;
                }
            }

            float ratio;
            if (p1Valid && p2Valid)
            {
                var spread = Mathf.Max(p1, p2) / Mathf.Min(p1, p2);
                if (spread <= agreeSpread)
                {
                    // 共识：几何平均
                    ratio = Mathf.Sqrt(p1 * p2);
                }
                else
                {
                    // 分歧：服装骨架压缩了中间骨骼（P1 虚高），信任解剖学放置（P2）
                    ratio = p2;
                    YuebyLogger.LogWarning("BoneMapping",
                        $"比例代理分歧: 段长比={p1:F3} 根距离比={p2:F3}，采用根距离比: {sourceFrame.name}");
                }
            }
            else if (p2Valid)
            {
                // P1 失效（短段/根对象）：P2 接管
                ratio = p2;
            }
            else if (p1Valid)
            {
                // P2 失效（近根骨骼）
                ratio = p1;
            }
            else
            {
                ratio = 1f;
            }

            // 钳制到保守范围
            if (ratio < clampLo || ratio > clampHi)
            {
                YuebyLogger.LogWarning("BoneMapping",
                    $"比例缩放比超出范围已钳制: {ratio:F3} (段长比={(p1Valid ? p1.ToString("F3") : "无效")} 根距离比={(p2Valid ? p2.ToString("F3") : "无效")})");
                ratio = Mathf.Clamp(ratio, clampLo, clampHi);
            }

            return ratio;
        }

        /// <summary>
        /// lossyScale 的几何平均，异常时返回 0
        /// </summary>
        private static float GetLossyGeom(Transform root)
        {
            if (root == null)
                return 0f;

            var s = root.lossyScale;
            if (s.x <= 0f || s.y <= 0f || s.z <= 0f)
                return 0f;

            return Mathf.Pow(s.x * s.y * s.z, 1f / 3f);
        }

        /// <summary>
        /// 按归一化名字在层级中查找骨骼（广度优先，返回最浅的第一个匹配）。
        /// 归一化：小写、按分隔符分词、剔除侧向词（left/right/l/r）后拼接。
        /// </summary>
        private static Transform FindBoneByName(Transform root, string normalizedName)
        {
            if (root == null)
                return null;

            var queue = new Queue<Transform>();
            for (int i = 0; i < root.childCount; i++)
                queue.Enqueue(root.GetChild(i));

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (NormalizeBoneName(current.name) == normalizedName)
                    return current;

                for (int i = 0; i < current.childCount; i++)
                    queue.Enqueue(current.GetChild(i));
            }

            return null;
        }

        /// <summary>
        /// 骨骼名归一化：小写、按 . _ - 空格分词、剔除侧向词（left/right/l/r）后拼接
        /// </summary>
        public static string NormalizeBoneName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return string.Empty;

            var tokens = name.ToLowerInvariant().Split(new[] { '.', '_', '-', ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
            var sb = new System.Text.StringBuilder();
            foreach (var token in tokens)
            {
                if (token == "l" || token == "r" || token == "left" || token == "right")
                    continue;
                sb.Append(token);
            }
            return sb.ToString();
        }

        /// <summary>
        /// 判断骨骼名是否为标准人形骨架骨骼（Head/Neck/Chest/Spine 等）。
        /// 用于匹配守卫：产物对象（碰撞体宿主、动骨链等非标准名）不得模糊匹配到
        /// 真实骨架骨骼（只能精确匹配或创建）。
        /// </summary>
        public static bool IsStandardSkeletonBone(string name)
        {
            var normalized = NormalizeBoneName(name);
            switch (normalized)
            {
                case "hips":
                case "pelvis":
                case "spine":
                case "spine1":
                case "spine2":
                case "spine3":
                case "chest":
                case "upperchest":
                case "lowerchest":
                case "neck":
                case "head":
                case "shoulder":
                case "shoulders":
                case "clavicle":
                case "upperarm":
                case "arm":
                case "forearm":
                case "lowerarm":
                case "elbow":
                case "hand":
                case "foot":
                case "leg":
                case "upperleg":
                case "lowerleg":
                case "thigh":
                case "calf":
                case "knee":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// 比例配准结果：Hips 锚点对（归一化根相对位置）+ 均匀比例系数 k。
        /// p_t = Hips_t + k·(p_s − Hips_s)；k=1 时代数上等价于纯平移配准（上一版行为）。
        /// </summary>
        private struct Registration
        {
            public Vector3 HipsSourceNorm;
            public Vector3 HipsTargetNorm;
            public float K;
        }

        /// <summary>
        /// 计算比例配准（懒缓存）：链根（Hips）锚点对 + 上部长跨度骨骼对估计的均匀比例 k。
        /// 压缩只发生在脊柱中段且只使跨度偏短（k 虚高），min 估计器丢弃被污染候选；
        /// Hips→Head 等端点跨度不受中段压缩影响（链条在其上方重新伸展）。
        /// </summary>
        private Registration ComputeRegistration(Transform targetRoot)
        {
            if (_registration.HasValue)
                return _registration.Value;

            var reg = new Registration { HipsSourceNorm = Vector3.zero, HipsTargetNorm = Vector3.zero, K = 1f };

            var sourceGeom = GetLossyGeom(SourceRoot);
            var targetGeom = GetLossyGeom(targetRoot);
            if (SourceRoot == null || targetRoot == null || sourceGeom < 1e-6f || targetGeom < 1e-6f)
            {
                _registration = reg;
                return reg;
            }

            // 链根锚点对收集（BFS 最浅真实骨骼层，容器配对被偏移显著性排除）
            var pairs = new List<(Vector3 s, Vector3 t)>();
            CollectChainRootPairs(targetRoot, sourceGeom, targetGeom, pairs);

            if (pairs.Count > 0)
            {
                var deltas = new List<Vector3>();
                foreach (var p in pairs)
                    deltas.Add(p.t - p.s);
                var medianDelta = MedianVector(deltas);

                // 锚点对 = Δ̂ 最接近中位数的候选
                var anchor = pairs[0];
                var bestDist = float.MaxValue;
                foreach (var p in pairs)
                {
                    var d = (p.t - p.s - medianDelta).magnitude;
                    if (d < bestDist)
                    {
                        bestDist = d;
                        anchor = p;
                    }
                }

                if ((anchor.t - anchor.s).magnitude > 2f)
                {
                    YuebyLogger.LogWarning("BoneMapping",
                        $"链根锚点偏移异常({(anchor.t - anchor.s).magnitude:F2}m)，请检查根对象选择是否正确");
                }

                reg.HipsSourceNorm = anchor.s;
                reg.HipsTargetNorm = anchor.t;

                // k 估计：仅从双方真实骨架的标准人形参考骨解析（按名字，与转移产物隔离，
                // 避免上一轮转移创建的骨骼污染比例——回声问题）
                const float minSpan = 0.3f;
                var kCandidates = new List<string>();
                var k = float.PositiveInfinity;
                var referenceNames = new[] { "head", "neck", "chest", "upperchest", "lowerchest", "spine", "shoulder", "clavicle", "upperarm" };
                foreach (var refName in referenceNames)
                {
                    var sourceBone = FindBoneByName(SourceRoot, refName);
                    var targetBone = FindBoneByName(targetRoot, refName);
                    if (sourceBone == null || targetBone == null)
                        continue;

                    var s = SourceRoot.worldToLocalMatrix.MultiplyPoint(sourceBone.position) / sourceGeom;
                    var t = targetRoot.worldToLocalMatrix.MultiplyPoint(targetBone.position) / targetGeom;

                    var spanS = s.y - anchor.s.y;
                    var spanT = t.y - anchor.t.y;
                    if (spanS <= minSpan || Mathf.Abs(spanT) <= minSpan)
                        continue;

                    var kc = spanT / spanS;
                    kCandidates.Add($"{refName}={kc:F3}");
                    if (kc < k)
                        k = kc;
                }

                if (float.IsInfinity(k))
                {
                    reg.K = 1f;
                    YuebyLogger.LogInfo("BoneMapping",
                        $"比例配准: k=1.000（无标准参考骨候选）| Δ̂=({medianDelta.x:F3}, {medianDelta.y:F3}, {medianDelta.z:F3}) (来源: 链根)");
                }
                else
                {
                    if (k < 0.8f || k > 1.25f)
                    {
                        YuebyLogger.LogWarning("BoneMapping", $"比例配准系数超出范围已钳制: k={k:F3}");
                        k = Mathf.Clamp(k, 0.8f, 1.25f);
                    }

                    reg.K = k;
                    YuebyLogger.LogInfo("BoneMapping",
                        $"比例配准: k={k:F3} | 候选: {string.Join(", ", kCandidates)} | Δ̂=({medianDelta.x:F3}, {medianDelta.y:F3}, {medianDelta.z:F3}) (来源: 链根)");
                }
            }
            else
            {
                // 回退：所有已映射骨骼对的中位数（至少 3 对才可信）——仅平移（k=1），虚拟零锚点
                var allDeltas = new List<Vector3>();
                foreach (var kvp in _targetCache)
                {
                    if (kvp.Key == null || kvp.Value == null || _autoCreatedObjects.Contains(kvp.Value))
                        continue;

                    var s = SourceRoot.worldToLocalMatrix.MultiplyPoint(kvp.Key.position) / sourceGeom;
                    var t = targetRoot.worldToLocalMatrix.MultiplyPoint(kvp.Value.position) / targetGeom;
                    allDeltas.Add(t - s);
                }

                if (allDeltas.Count >= 3)
                {
                    var medianDelta = MedianVector(allDeltas);
                    if (medianDelta.magnitude > 2f)
                    {
                        YuebyLogger.LogWarning("BoneMapping", $"根原点配准偏移异常({medianDelta.magnitude:F2}m)，已钳制到2m");
                        medianDelta = medianDelta.normalized * 2f;
                    }

                    reg.HipsSourceNorm = Vector3.zero;
                    reg.HipsTargetNorm = medianDelta;
                    reg.K = 1f;
                    YuebyLogger.LogInfo("BoneMapping",
                        $"比例配准: k=1.000 | Δ̂=({medianDelta.x:F3}, {medianDelta.y:F3}, {medianDelta.z:F3}) (来源: 映射对中位数{allDeltas.Count}对)");
                }
                else
                {
                    YuebyLogger.LogWarning("BoneMapping", "无法计算根原点配准偏移（无可用锚点），位置锚定退化为根相对映射");
                }
            }

            _registration = reg;
            return reg;
        }

        private void CollectChainRootPairs(Transform targetRoot, float sourceGeom, float targetGeom, List<(Vector3 s, Vector3 t)> pairs)
        {
            // BFS 从浅到深解析链根：最浅的"映射到真实骨骼"的源骨骼即锚点。
            // 容器配对（如 Armature→Armature，双方都在根原点上，根相对偏移≈0）
            // 被偏移显著性检查自然排除，只有真实骨骼（如 Hips，偏移≈0.9m）成为锚点。
            var queue = new Queue<Transform>();
            for (int i = 0; i < SourceRoot.childCount; i++)
                queue.Enqueue(SourceRoot.GetChild(i));

            int depth = 0;
            while (queue.Count > 0 && depth < 3)
            {
                int levelCount = queue.Count;
                for (int i = 0; i < levelCount; i++)
                {
                    var child = queue.Dequeue();

                    // 解析映射：缓存优先，其次仅查找模式（不弹窗、不创建）
                    Transform mapped = null;
                    if (_targetCache.TryGetValue(child, out var cached) && cached != null &&
                        !_autoCreatedObjects.Contains(cached))
                    {
                        mapped = cached;
                    }
                    else
                    {
                        var resolved = GetOrCreateTargetObject(child, targetRoot, false);
                        if (resolved != null && !_autoCreatedObjects.Contains(resolved.transform))
                            mapped = resolved.transform;
                    }

                    if (mapped == null)
                    {
                        for (int c = 0; c < child.childCount; c++)
                            queue.Enqueue(child.GetChild(c));
                        continue;
                    }

                    var s = SourceRoot.worldToLocalMatrix.MultiplyPoint(child.position) / sourceGeom;
                    var t = targetRoot.worldToLocalMatrix.MultiplyPoint(mapped.position) / targetGeom;

                    if (s.magnitude < 0.1f || t.magnitude < 0.1f)
                    {
                        // 映射到了根原点上的容器（如 Armature→Armature）：不算解剖锚点，继续向下
                        for (int c = 0; c < child.childCount; c++)
                            queue.Enqueue(child.GetChild(c));
                        continue;
                    }

                    pairs.Add((s, t));
                }

                if (pairs.Count > 0)
                    break; // 已找到最浅真实映射层，不再深入

                depth++;
            }
        }

        private static Vector3 MedianVector(List<Vector3> values)
        {
            var xs = new List<float>();
            var ys = new List<float>();
            var zs = new List<float>();
            foreach (var v in values)
            {
                xs.Add(v.x);
                ys.Add(v.y);
                zs.Add(v.z);
            }
            xs.Sort();
            ys.Sort();
            zs.Sort();
            var mid = values.Count / 2;
            return new Vector3(xs[mid], ys[mid], zs[mid]);
        }

        /// <summary>
        /// 获取目标帧的比例缩放比：真实骨骼实时计算，自动创建的骨骼继承创建时记录的比例
        /// </summary>
        protected float GetFrameRatio(Transform sourceFrame, Transform targetFrame)
        {
            if (!_autoCreatedObjects.Contains(targetFrame))
                return ComputeRegionRatio(sourceFrame, targetFrame);

            return _createdBoneRatio.TryGetValue(targetFrame, out var ratio) ? ratio : 1f;
        }

        /// <summary>
        /// 判断两个骨骼的段长（到父级的偏移长度）是否兼容，用于拦截语义组误配
        /// </summary>
        private bool IsSegmentLengthCompatible(Transform source, Transform target)
        {
            const float minLength = 0.05f;

            if (source == null || target == null)
                return true;

            var sourceLength = source.localPosition.magnitude;
            var targetLength = target.localPosition.magnitude;

            // 段长过短时不作为判据
            if (sourceLength < minLength || targetLength < minLength)
                return true;

            var ratio = targetLength / sourceLength;
            return ratio >= 0.5f && ratio <= 2f;
        }

        protected string GetCachedPath(Transform transform, Transform root)
        {
            if (transform == null || root == null)
                return "";

            var cacheKey = transform;
            if (_pathCache.TryGetValue(cacheKey, out var cachedPath))
                return cachedPath;

            var path = GetRelativePath(root, transform);
            _pathCache[cacheKey] = path;
            return path;
        }

        protected Transform FindTargetInCache(Transform source)
        {
            if (source == null)
                return null;

            return _targetCache.TryGetValue(source, out var cachedTarget) ? cachedTarget : null;
        }

        protected GameObject GetOrCreateTargetObject(Transform source, Transform targetRoot, bool createIfNotExist = true)
        {
            if (source == null || targetRoot == null)
                return null;

            // 1. 检查停止标志
            if (ShouldStopTransfer())
            {
                return null;
            }

            // 2. 检查跳过缓存
            if (_skippedBones.Contains(source))
            {
                return null;
            }

            // 3. 检查缓存
            var cachedTarget = FindTargetInCache(source);
            if (cachedTarget != null)
                return cachedTarget.gameObject;

            // 4. 如果是根对象，直接返回
            var relativePath = GetRelativePath(SourceRoot, source);
            if (string.IsNullOrEmpty(relativePath))
                return targetRoot.gameObject;

            // 仅查找模式（createIfNotExist = false）：不弹窗、不创建对象，
            // 只返回已缓存、高置信度或已记录用户决策的映射
            if (!createIfNotExist)
            {
                if (_enableSmartBoneMapping && _boneMappingManager != null)
                {
                    var lookupResult = _boneMappingManager.FindBestMatch(source, SourceRoot, targetRoot, _autoCreatedObjects);
                    if (lookupResult != null && lookupResult.Target != null && lookupResult.IsHighConfidence &&
                        // 产物对象不通过模糊匹配落到真实骨骼（仅查找模式无法弹窗，直接视为未命中）
                        !(lookupResult.Strategy == "模糊名称匹配" &&
                          !IsStandardSkeletonBone(source.name) &&
                          IsStandardSkeletonBone(lookupResult.Target.name)))
                    {
                        _targetCache[source] = lookupResult.Target;
                        return lookupResult.Target.gameObject;
                    }

                    if (_crossTargetDecisions.TryGetValue(relativePath, out var lookupDecision))
                    {
                        // 用户已明确跳过该骨骼
                        if (lookupDecision.ChoiceType == BoneMappingUserChoice.Skip)
                        {
                            if (!_skippedBones.Contains(source))
                            {
                                _skippedBones.Add(source);
                            }
                            return null;
                        }

                        // 用户已选择过候选项
                        if (lookupDecision.ChoiceType == BoneMappingUserChoice.SelectCandidate &&
                            !string.IsNullOrEmpty(lookupDecision.SelectedTargetRelativePath))
                        {
                            var selectedTarget = FindByRelativePath(targetRoot, lookupDecision.SelectedTargetRelativePath);
                            if (selectedTarget != null)
                            {
                                _boneMappingManager.AddManualMapping(source, selectedTarget);
                                _targetCache[source] = selectedTarget;
                                return selectedTarget.gameObject;
                            }
                        }
                    }
                }

                return null;
            }

            // 3. 使用智能骨骼映射系统
            if (_enableSmartBoneMapping && _boneMappingManager != null)
            {
                // 传递自动创建的对象列表，避免它们成为匹配候选项
                var mappingResult = _boneMappingManager.FindBestMatch(source, SourceRoot, targetRoot, _autoCreatedObjects);

                // 如果有高置信度匹配，直接使用
                if (mappingResult != null && mappingResult.Target != null && mappingResult.IsHighConfidence)
                {
                    // 模糊匹配降级守卫：
                    // a) 产物对象（碰撞体宿主/动骨链等非标准名）不应模糊匹配到真实骨架骨骼——
                    //    语义组包含匹配会把复合名（Hips2_Lower_Col）当作其前缀骨骼（Hips）的变体，
                    //    产物只能精确匹配或创建，绝不模糊落到别人的骨骼上
                    // b) 段长差异过大——语义组误配（如 Breast→Chest）
                    var artifactToRealBone = !IsStandardSkeletonBone(source.name) &&
                                             IsStandardSkeletonBone(mappingResult.Target.name);
                    if (mappingResult.Strategy == "模糊名称匹配" &&
                        (artifactToRealBone || !IsSegmentLengthCompatible(source, mappingResult.Target)))
                    {
                        var demoteReason = artifactToRealBone ? "产物对象不应模糊匹配到真实骨骼" : "段长差异过大";
                        YuebyLogger.LogWarning("BoneMapping",
                            $"模糊匹配降级为手动确认（{demoteReason}）: {source.name} -> {mappingResult.Target.name}");
                    }
                    else
                    {
                        _targetCache[source] = mappingResult.Target;
                        return mappingResult.Target.gameObject;
                    }
                }

                // 其他情况（低置信度或无匹配）：需要用户决策

                // 1. 检查跨目标决策缓存
                var sourceRelativePath = relativePath;
                CrossTargetUserDecision cachedDecision = null;
                if (_crossTargetDecisions.TryGetValue(sourceRelativePath, out cachedDecision))
                {
                    // 应用缓存的决策
                    YuebyLogger.LogInfo("BoneMapping", $"应用上次决策: {source.name} ({cachedDecision.ChoiceType})");

                    switch (cachedDecision.ChoiceType)
                    {
                        case BoneMappingUserChoice.SelectCandidate:
                            // 根据相对路径查找候选项
                            if (!string.IsNullOrEmpty(cachedDecision.SelectedTargetRelativePath))
                            {
                                var previouslySelectedTarget = FindByRelativePath(targetRoot, cachedDecision.SelectedTargetRelativePath);
                                if (previouslySelectedTarget != null)
                                {
                                    _boneMappingManager.AddManualMapping(source, previouslySelectedTarget);
                                    _targetCache[source] = previouslySelectedTarget;
                                    return previouslySelectedTarget.gameObject;
                                }
                            }
                            break;

                        case BoneMappingUserChoice.CreateNew:
                            var newTarget = CreateTargetObjectSmart(source, targetRoot);
                            if (newTarget != null)
                            {
                                _targetCache[source] = newTarget;
                                return newTarget.gameObject;
                            }
                            return null;

                        case BoneMappingUserChoice.Skip:
                            if (!_skippedBones.Contains(source))
                            {
                                _skippedBones.Add(source);
                            }
                            return null;

                        case BoneMappingUserChoice.Stop:
                            _transferStopped = true;
                            return null;
                    }
                }

                // 2. 没有缓存决策，弹窗让用户选择
                List<Transform> candidates = null;
                if (mappingResult != null && mappingResult.Candidates != null && mappingResult.Candidates.Count > 0)
                {
                    candidates = mappingResult.Candidates;
                }
                else
                {
                    // 完全没有候选项，传递空列表
                    candidates = new List<Transform>();
                }

                BoneMappingUserResult userResult = null;
                bool userMadeChoice = false;

                // 查找最近匹配的父级骨骼
                var nearestMatchedParent = FindNearestMatchedParent(source, SourceRoot, targetRoot);

                BoneMappingRecommendationWindow.Show(
                    source,
                    SourceRoot,
                    targetRoot,
                    candidates,
                    result =>
                    {
                        userResult = result;
                        userMadeChoice = true;
                    },
                    nearestMatchedParent
                );

                // 3. 处理用户选择并记录到跨目标缓存
                if (userMadeChoice && userResult != null)
                {
                    // 记录到跨目标决策缓存
                    var decision = new CrossTargetUserDecision
                    {
                        ChoiceType = userResult.ChoiceType
                    };

                    switch (userResult.ChoiceType)
                    {
                        case BoneMappingUserChoice.SelectCandidate:
                            if (userResult.SelectedTarget != null)
                            {
                                // 记录候选项的相对路径
                                decision.SelectedTargetRelativePath = GetRelativePath(targetRoot, userResult.SelectedTarget);
                                _crossTargetDecisions[sourceRelativePath] = decision;

                                _boneMappingManager.AddManualMapping(source, userResult.SelectedTarget);
                                _targetCache[source] = userResult.SelectedTarget;
                                return userResult.SelectedTarget.gameObject;
                            }
                            break;

                        case BoneMappingUserChoice.CreateNew:
                            _crossTargetDecisions[sourceRelativePath] = decision;

                            // 智能创建：基于父级匹配来创建新骨骼
                            var newTarget = CreateTargetObjectSmart(source, targetRoot);
                            if (newTarget != null)
                            {
                                _targetCache[source] = newTarget;
                                return newTarget.gameObject;
                            }
                            return null;

                        case BoneMappingUserChoice.Skip:
                            _crossTargetDecisions[sourceRelativePath] = decision;
                            if (!_skippedBones.Contains(source))
                            {
                                _skippedBones.Add(source);
                            }
                            return null; // 直接返回 null，不创建对象

                        case BoneMappingUserChoice.Stop:
                            YuebyLogger.LogWarning("BoneMapping",
                                $"用户停止转移流程");
                            _transferStopped = true;
                            return null; // 返回 null 并设置停止标志
                    }
                }

                // 用户没有做出选择（不应该发生），返回 null
                return null;
            }

            // 如果未启用智能映射，返回 null（不再自动创建）
            YuebyLogger.LogWarning("BoneMapping", $"智能骨骼映射未启用，无法为 {source.name} 找到目标");
            return null;
        }

        /// <summary>
        /// 智能创建目标对象：基于父级匹配来确定创建位置
        /// </summary>
        protected Transform CreateTargetObjectSmart(Transform source, Transform targetRoot)
        {
            if (source == null || targetRoot == null)
                return null;

            // 如果是根对象，直接返回
            if (source == SourceRoot)
                return targetRoot;

            // 找到源骨骼的父级
            var sourceParent = source.parent;
            if (sourceParent == null)
                return null;

            // 递归找到父级在目标模型中的对应位置
            Transform targetParent = null;

            if (sourceParent == SourceRoot)
            {
                // 父级是根，直接使用目标根
                targetParent = targetRoot;
            }
            else
            {
                // 递归查找父级的映射（不创建新对象，只查找）
                var parentObject = GetOrCreateTargetObject(sourceParent, targetRoot, false);
                if (parentObject != null)
                {
                    targetParent = parentObject.transform;
                }
                else
                {
                    // 如果父级没有找到，尝试递归创建父级
                    targetParent = CreateTargetObjectSmart(sourceParent, targetRoot);
                }
            }

            if (targetParent == null)
            {
                YuebyLogger.LogWarning("BoneMapping", $"无法找到父级映射，使用目标根: {source.name}");
                targetParent = targetRoot;
            }

            // 在找到的父级下创建新骨骼
            var existingChild = targetParent.Find(source.name);
            if (existingChild != null)
            {
                // 已存在的同名对象一律原样返回——转移绝不移动目标上任何已有骨骼的 Transform
                return existingChild;
            }

            var newGo = new GameObject(source.name);
            newGo.transform.SetParent(targetParent, false);

            // 计算比例缩放比（边界骨骼实时计算，链内骨骼继承父级比例）
            bool isBoundary = !_autoCreatedObjects.Contains(targetParent);
            float ratio = 1f;
            if (_proportionalPlacement)
            {
                if (isBoundary)
                {
                    ratio = ComputeRegionRatio(sourceParent, targetParent);
                }
                else if (!_createdBoneRatio.TryGetValue(targetParent, out ratio))
                {
                    ratio = 1f;
                }
            }

            // 复制Transform信息（边界骨骼无条件锚定世界/解剖位置，链内骨骼保持源相对几何）。
            // 锚定即"一比一"语义：等价于移到世界空间复制再挂回对应父级，对父级容器
            // （如 YM_STORE）两侧位置不同的情况免疫——逐字复制在该场景必然漂移。
            // _compensateCreatedFrame 不再门控边界位置（它仍门控插件组件参数补偿）；
            // 病态帧由下方守卫回退逐字。
            bool frameMapped = false;
            if (isBoundary)
            {
                // 源父帧局部 → 源根局部 → 世界 → 目标根局部 → 目标父帧局部
                // （位置用完整仿射映射锚定解剖位置；旋转仅取线性部分；守卫仅校验线性部分）
                var m = targetParent.worldToLocalMatrix
                    * targetRoot.localToWorldMatrix
                    * SourceRoot.worldToLocalMatrix
                    * sourceParent.localToWorldMatrix;

                // 帧健全性检查：镜像/异常缩放/异常旋转/异常偏移放大量时回退逐字复制
                var det = m.determinant;
                var s = Mathf.Pow(Mathf.Abs(det), 1f / 3f);
                var angle = Quaternion.Angle(Quaternion.identity, m.rotation);
                var mappedOffset = m.MultiplyVector(source.localPosition);
                var offsetRatio = source.localPosition.magnitude > 1e-6f
                    ? mappedOffset.magnitude / source.localPosition.magnitude
                    : 1f;

                if (det < 0f)
                {
                    YuebyLogger.LogWarning("BoneMapping", $"帧映射含镜像(det: {det:F3})，回退逐字复制: {source.name}");
                }
                else if (float.IsNaN(s) || float.IsInfinity(s) || s < 0.1f || s > 10f)
                {
                    YuebyLogger.LogWarning("BoneMapping", $"帧缩放比异常(s: {s:F3})，回退逐字复制: {source.name}");
                }
                else if (angle > 75f)
                {
                    YuebyLogger.LogWarning("BoneMapping", $"帧旋转差过大({angle:F1}°)，回退逐字复制: {source.name}");
                }
                else if (offsetRatio < 0.25f || offsetRatio > 4f)
                {
                    YuebyLogger.LogWarning("BoneMapping", $"偏移放大量异常({offsetRatio:F2})，回退逐字复制: {source.name}");
                }
                else if (angle > 30f)
                {
                    // 姿势差异过大（A/T-pose 等）：源根相对位置依赖姿势，改为偏移保持跟随父级
                    newGo.transform.localPosition = mappedOffset * ratio;
                    newGo.transform.localRotation = m.rotation * source.localRotation;
                    frameMapped = true;

                    if (angle > 35f)
                    {
                        YuebyLogger.LogInfo("BoneMapping", $"姿势差异较大({angle:F1}°)，使用偏移保持: {source.name}");
                    }
                }
                else
                {
                    // 位置锚定 + 比例配准：p_t = Hips_t + k·(p_s − Hips_s)（归一化根相对空间）。
                    // k=1 时代数上等价于纯平移配准；k 吸收目标骨架的真实比例差异。
                    var sourceGeom = GetLossyGeom(SourceRoot);
                    var targetGeom = GetLossyGeom(targetRoot);
                    var tMatrix = targetParent.worldToLocalMatrix * targetRoot.localToWorldMatrix;
                    var registration = ComputeRegistration(targetRoot);
                    var p_s = SourceRoot.worldToLocalMatrix.MultiplyPoint(source.position) / sourceGeom;
                    var p_t = registration.HipsTargetNorm + registration.K * (p_s - registration.HipsSourceNorm);
                    var anchoredPos = tMatrix.MultiplyPoint(p_t * targetGeom);
                    newGo.transform.localPosition = anchoredPos;
                    newGo.transform.localRotation = m.rotation * source.localRotation;
                    frameMapped = true;

                    // 诊断日志：锚定与偏移保持路径分歧显著时输出
                    var offsetPreservingPos = mappedOffset * ratio;
                    var divergence = (anchoredPos - offsetPreservingPos).magnitude;
                    if (divergence > 0.02f)
                    {
                        YuebyLogger.LogInfo("BoneMapping",
                            $"位置锚定: {source.name} | 偏移保持: {offsetPreservingPos:F3} | 锚定: {anchoredPos:F3} | k={registration.K:F3} | 分歧: {divergence:F3}m");
                    }

                    // 诊断日志：仅在实际发生显著补偿时输出
                    if (angle > 1f || Mathf.Abs(s - 1f) > 0.01f || Mathf.Abs(ratio - 1f) > 0.05f)
                    {
                        YuebyLogger.LogInfo("BoneMapping",
                            $"创建骨骼帧映射: {source.name} | 帧旋转差: {angle:F1}° | 缩放比: {s:F3} | 比例: {ratio:F3}");
                    }
                }
            }

            if (!frameMapped)
            {
                newGo.transform.localPosition = source.localPosition * ratio;
                newGo.transform.localRotation = source.localRotation;
            }

            // 缩放补偿：让创建骨骼的 lossyScale 与源骨骼一致，链内逐字偏移才能还原源几何
            var parentLossy = targetParent.lossyScale;
            if (parentLossy.x > 1e-6f && parentLossy.y > 1e-6f && parentLossy.z > 1e-6f)
            {
                newGo.transform.localScale = new Vector3(
                    source.lossyScale.x / parentLossy.x,
                    source.lossyScale.y / parentLossy.y,
                    source.lossyScale.z / parentLossy.z);
            }
            else
            {
                newGo.transform.localScale = source.localScale;
            }

            // 记录比例供链内子骨骼继承
            _createdBoneRatio[newGo.transform] = ratio;

            UnityEditor.Undo.RegisterCreatedObjectUndo(newGo, $"Create Object: {source.name}");

            // 记录自动创建的对象，避免被当作匹配候选项
            _autoCreatedObjects.Add(newGo.transform);

            return newGo.transform;
        }

        protected string GetRelativePath(Transform root, Transform target)
        {
            if (target == root)
                return "";

            var path = new System.Text.StringBuilder();
            var current = target;

            while (current != null && current != root)
            {
                if (path.Length > 0)
                    path.Insert(0, "/");
                path.Insert(0, current.name);
                current = current.parent;
            }

            if (current != root)
                return "";

            return path.ToString();
        }

        /// <summary>
        /// 根据相对路径查找Transform
        /// </summary>
        protected Transform FindByRelativePath(Transform root, string relativePath)
        {
            if (root == null || string.IsNullOrEmpty(relativePath))
                return null;

            var pathParts = relativePath.Split('/');
            var current = root;

            foreach (var part in pathParts)
            {
                var child = current.Find(part);
                if (child == null)
                    return null;
                current = child;
            }

            return current;
        }

        /// <summary>
        /// 查找源骨骼的最近匹配父级（在目标对象上）
        /// 从源骨骼的父级开始向上遍历，返回第一个成功匹配的父级骨骼（不包括根对象）
        /// </summary>
        public Transform FindNearestMatchedParent(Transform source, Transform sourceRoot, Transform targetRoot)
        {
            if (source == null || sourceRoot == null || targetRoot == null)
                return null;

            var current = source.parent;

            // 从当前骨骼的父级开始向上遍历
            while (current != null && current != sourceRoot)
            {
                // 尝试使用骨骼映射管理器查找匹配
                if (_boneMappingManager != null)
                {
                    var mappingResult = _boneMappingManager.FindBestMatch(current, sourceRoot, targetRoot, _autoCreatedObjects);
                    if (mappingResult != null && mappingResult.Target != null && mappingResult.Confidence >= 0.8f)
                    {
                        // 找到第一个高置信度匹配且不是根对象的父级，立即返回
                        if (mappingResult.Target != targetRoot)
                        {
                            YuebyLogger.LogInfo("BoneMapping", 
                                $"找到最近匹配父级: {current.name} -> {mappingResult.Target.name} (置信度: {mappingResult.Confidence:P0})");
                            return mappingResult.Target;
                        }
                    }
                }

                current = current.parent;
            }

            return null;
        }

        protected T CopyComponentWithUndo<T>(GameObject source, GameObject target, string undoName = null) where T : Component
        {
            if (source == null || target == null)
            {
                YuebyLogger.LogError("ComponentTransfer", $"Source or target is null when copying {typeof(T).Name}");
                return null;
            }

            var sourceComponent = source.GetComponent<T>();
            if (sourceComponent == null)
                return null;

            try
            {
                UnityEditor.Undo.RegisterCompleteObjectUndo(target, undoName ?? $"Transfer {typeof(T).Name}");

                ComponentUtility.CopyComponent(sourceComponent);
                var targetComponent = target.GetComponent<T>();

                if (targetComponent != null)
                {
                    UnityEditor.Undo.RegisterCompleteObjectUndo(targetComponent, $"Modify {typeof(T).Name}");
                    ComponentUtility.PasteComponentValues(targetComponent);
                }
                else
                {
                    ComponentUtility.PasteComponentAsNew(target);
                    targetComponent = target.GetComponent<T>();
                    if (targetComponent != null)
                    {
                        UnityEditor.Undo.RegisterCreatedObjectUndo(targetComponent, $"Create {typeof(T).Name}");
                    }
                }

                if (targetComponent != null)
                {
                    UnityEditor.EditorUtility.SetDirty(target);
                    UnityEditor.EditorUtility.SetDirty(targetComponent);
                }

                return targetComponent;
            }
            catch (System.Exception e)
            {
                YuebyLogger.LogError("ComponentTransfer", $"Exception while copying {typeof(T).Name} from {source.name} to {target.name}: {e.Message}");
                return null;
            }
        }

        public virtual void DrawSettings()
        {
            // 默认空实现，子类可选择性重写
        }
        
        public abstract bool ExecuteTransfer(Transform sourceRoot, Transform targetRoot);
        
        public abstract bool CanTransfer(Transform sourceRoot, Transform targetRoot);

        // 设置根对象的方法
        protected void SetRootObjects(Transform sourceRoot, Transform targetRoot)
        {
            SourceRoot = sourceRoot;
            TargetRoot = targetRoot;
            ClearCaches();

            // 重置窗口的全局停止标志
            BoneMappingRecommendationWindow.ResetGlobalStopFlag();
        }
    }
}