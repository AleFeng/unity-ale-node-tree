using System;
using System.Collections.Generic;
using Ale.Condition;
using UnityEngine;

namespace Ale.NodeTree.Runtime
{
    /// <summary>
    /// 节点树实时存档管理器（静态单例）。
    /// 以「标签（Tag）」承载每个节点的运行时状态（解锁 / 完成 / 自定义），不写死 bool 便于扩展；
    /// 不继承 MonoBehaviour、不自动落盘。宿主游戏存档系统通过 Get/Set 读写整份数据，
    /// 或用 Save/Load 进行 JSON 序列化；实际持久化（磁盘 / PlayerPrefs）由宿主负责。
    /// <para>除各节点的标签外，还存一个<b>当前聚焦的节点</b>（<see cref="FocusedNodeId"/>），
    /// 供 UI 打开时定位到那里。</para>
    /// <para>实现 <see cref="INodeTreeStateSource"/>，供条件系统（<c>NodeTree.NodeFinished</c> /
    /// <c>NodeTree.NodeUnlocked</c> 等判定器）读取节点标签。</para>
    /// <para>解锁条件要问本包之外的系统时，把宿主的服务上下文赋给
    /// <see cref="ExternalServices"/>。</para>
    /// </summary>
    public class NodeTreeSaveDataManager : INodeTreeStateSource
    {
        private static NodeTreeSaveDataManager _instance; // 单例实例
        /// <summary>获取全局单例，首次访问时自动创建。</summary>
        public static NodeTreeSaveDataManager Instance => _instance ??= new NodeTreeSaveDataManager();

        /// <summary>
        /// 关闭 Domain Reload（Enter Play Mode Options → 取消 Reload Domain）时，静态 _instance
        /// 会跨播放会话残留，使上一次运行的标签状态带入下一次运行。进入 Play 时置空，
        /// 保证每次运行都从干净状态开始（下次访问 Instance 会重建）。
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _instance = null;

        /// <summary>单个节点的标签状态（可序列化）。</summary>
        [Serializable]
        public class NodeTagState
        {
            public string nodeId;                              // 节点ID（键）
            public List<string> tags = new List<string>();     // 该节点当前挂载的标签集合
        }

        /// <summary>
        /// 节点树存档数据结构（可序列化）。
        /// 供宿主游戏存档系统通过 Get/Set 整体读写、Save/Load 进行 JSON 序列化。
        /// </summary>
        [Serializable]
        public class NodeTreeSaveData
        {
            public List<NodeTagState> nodes = new List<NodeTagState>(); // 各节点的标签状态
            public string focusedNodeId = string.Empty;                 // 当前聚焦的节点ID（UI打开时回到这里）
        }

        private NodeTreeSaveData _data = new NodeTreeSaveData(); // 当前运行时存档数据

        // 与 _data 并行的 O(1) 查询镜像（HashSet 不可序列化，仅运行时加速；随 _data 同步维护）。
        private readonly Dictionary<string, HashSet<string>> _tagSets = new Dictionary<string, HashSet<string>>();

        // 条件求值上下文（懒建）：把本管理器作为 INodeTreeStateSource 暴露给判定器。
        private NodeTreeConditionContext _context;
        private NodeTreeConditionContext Context
            => _context ??= new NodeTreeConditionContext(this, null, _externalServices);

        private IConditionContext _externalServices;

        /// <summary>
        /// 宿主注入的<b>外部服务上下文</b>：本包提供不了的服务（<see cref="INodeTreeStateSource"/> 之外的）
        /// 由它接管。默认 <c>null</c>，即行为与注入前完全一致。
        ///
        /// <para><b>为什么需要它</b>：节点的解锁条件常常要问别的系统——「在某个分支选了第几项」
        /// 「有没有那件道具」「第几天」。这类判定器取不到自己的数据源时一律 fail-closed 返回 false，
        /// 表现为<b>条件永不成立且毫无征兆</b>。把宿主自己的 <see cref="IConditionContext"/>
        /// （如 Toolkit 的 <c>ConditionContext</c>，按接口登记好各服务）赋给本属性即可打通。</para>
        ///
        /// <para>⚠️ <b>进 Play 会被清空</b>：本类是静态单例，<c>ResetStatics</c> 在
        /// <c>SubsystemRegistration</c> 时把 <c>_instance</c> 整个置空，注入的上下文一并蒸发。
        /// 宿主必须在每次进入播放后重新注入，且要早于第一次条件求值。</para>
        /// </summary>
        public IConditionContext ExternalServices
        {
            get => _externalServices;
            set
            {
                _externalServices = value;
                _context = null;   // 上下文是懒建缓存，换了服务必须丢弃重建，否则新注入静默不生效
            }
        }

        // ── 聚焦节点 ────────────────────────────────────────────────────────────

        /// <summary>
        /// 当前<b>聚焦</b>的节点 ID：UI 打开时会自动滚到它，通常由业务在解锁新节点时写成最新解锁的那个。
        /// 随存档一起 Get / Set / Save / Load；为空表示还没聚焦过（UI 保持原位不动）。
        ///
        /// <para>本类是全局单例，这个值也就只有<b>全局一份</b> —— 与标签状态一样不区分节点树资产。</para>
        ///
        /// <para>UI 侧的入口是 <c>UINodeTreeWindow.FocusedNodeId</c> 与 <c>FocusNode(nodeId)</c>：
        /// 前者与本属性等价（只记录），后者连带把视口滚过去。窗口开着的时候直接写本属性也没问题，
        /// 窗口每帧都会把它同步到 Inspector 上的镜像字段，只是不会自己滚过去。</para>
        /// </summary>
        public string FocusedNodeId
        {
            get => _data.focusedNodeId;
            set => _data.focusedNodeId = value ?? string.Empty;
        }

        // ── 通用标签查询 / 修改 ──────────────────────────────────────────────────

        /// <summary>查询指定节点是否挂载某标签。</summary>
        public bool HasTag(string nodeId, string tag)
            => !string.IsNullOrEmpty(nodeId) && _tagSets.TryGetValue(nodeId, out var set) && set.Contains(tag);

        /// <summary>为指定节点挂上某标签（已存在则忽略，List 与镜像同步）。</summary>
        public void AddTag(string nodeId, string tag)
        {
            if (string.IsNullOrEmpty(nodeId) || string.IsNullOrEmpty(tag)) return;
            if (!_tagSets.TryGetValue(nodeId, out var set))
            {
                set = new HashSet<string>();
                _tagSets[nodeId] = set;
            }
            if (set.Add(tag)) GetOrCreateState(nodeId).tags.Add(tag); // 新增才追加，避免重复
        }

        /// <summary>移除指定节点的某标签（List 与镜像同步）。</summary>
        public void RemoveTag(string nodeId, string tag)
        {
            if (string.IsNullOrEmpty(nodeId) || string.IsNullOrEmpty(tag)) return;
            if (_tagSets.TryGetValue(nodeId, out var set) && set.Remove(tag))
                FindState(nodeId)?.tags.Remove(tag);
        }

        /// <summary>返回指定节点当前的标签集合（只读；无记录时为空集合）。</summary>
        public IReadOnlyCollection<string> GetTags(string nodeId)
            => !string.IsNullOrEmpty(nodeId) && _tagSets.TryGetValue(nodeId, out var set)
                ? set
                : Array.Empty<string>();

        /// <summary>清空指定节点的全部标签记录。</summary>
        public void ClearNode(string nodeId)
        {
            if (string.IsNullOrEmpty(nodeId)) return;
            if (_tagSets.Remove(nodeId))
            {
                int idx = _data.nodes.FindIndex(n => n != null && n.nodeId == nodeId);
                if (idx >= 0) _data.nodes.RemoveAt(idx);
            }
        }

        // ── Get / Set：供宿主存档系统整体读写（不自动保存 / 加载） ──────────────────

        /// <summary>返回当前存档数据的深拷贝，供宿主读取并持久化。修改副本不影响内部状态。</summary>
        public NodeTreeSaveData Get()
        {
            var copy = new NodeTreeSaveData { focusedNodeId = _data.focusedNodeId };
            foreach (var n in _data.nodes)
            {
                if (n == null || string.IsNullOrEmpty(n.nodeId)) continue;
                var ns = new NodeTagState { nodeId = n.nodeId };
                if (n.tags != null) ns.tags.AddRange(n.tags);
                copy.nodes.Add(ns);
            }
            return copy;
        }

        /// <summary>用外部传入的存档数据覆盖当前状态（通常在加载存档时调用）。data 为 null 时直接返回。</summary>
        public void Set(NodeTreeSaveData data)
        {
            if (data == null) return;
            _data = new NodeTreeSaveData { focusedNodeId = data.focusedNodeId ?? string.Empty };
            if (data.nodes != null)
            {
                foreach (var n in data.nodes)
                {
                    if (n == null || string.IsNullOrEmpty(n.nodeId)) continue;
                    var ns = new NodeTagState { nodeId = n.nodeId };
                    if (n.tags != null) ns.tags.AddRange(n.tags);
                    _data.nodes.Add(ns);
                }
            }
            RebuildSets();
        }

        // ── Save / Load：JSON 序列化辅助（零外部依赖，落盘交宿主） ──────────────────

        /// <summary>将当前存档数据序列化为 JSON 字符串（使用 JsonUtility）。</summary>
        public string Save() => JsonUtility.ToJson(_data);

        /// <summary>从 JSON 字符串反序列化并覆盖当前存档数据。json 为空时直接返回，不清空现有数据。</summary>
        public void Load(string json)
        {
            if (string.IsNullOrEmpty(json)) return;
            var loaded = JsonUtility.FromJson<NodeTreeSaveData>(json);
            Set(loaded);
        }

        /// <summary>清空所有标签记录，重置为初始状态。</summary>
        public void Reset()
        {
            _data = new NodeTreeSaveData();
            _tagSets.Clear();
        }

        // ── 便捷门面：按条件置标签（内部自判条件、返回是否成功） ────────────────────

        /// <summary>
        /// 尝试为节点挂上某标签：取该节点对应标签的挂载条件并求值，通过（或无规则 / 空条件）则挂上并返回 true；
        /// 不通过则不挂、返回 false。已挂载则直接返回 true。
        /// </summary>
        /// <param name="config">节点所属的 NodeTreeData（用于定位节点及其标签规则）。</param>
        /// <param name="nodeId">节点的唯一标识符。</param>
        /// <param name="tag">要挂载的标签名称。</param>
        public bool TrySetTag(NodeTreeData config, string nodeId, string tag)
        {
            if (config == null || string.IsNullOrEmpty(nodeId) || string.IsNullOrEmpty(tag)) return false;
            if (HasTag(nodeId, tag)) return true;

            var node = config.GetNode(nodeId);
            if (node == null) return false;
            if (!EvaluateTagRule(node, tag)) return false;

            AddTag(nodeId, tag);
            return true;
        }

        /// <summary>尝试将节点置为已解锁（等价于 TrySetTag(config, nodeId, "Unlock")）。</summary>
        public bool TrySetUnlock(NodeTreeData config, string nodeId) => TrySetTag(config, nodeId, NodeTreeTags.Unlock);

        /// <summary>尝试将节点置为已完成（等价于 TrySetTag(config, nodeId, "Finished")）。</summary>
        public bool TrySetFinished(NodeTreeData config, string nodeId) => TrySetTag(config, nodeId, NodeTreeTags.Finished);

        /// <summary>
        /// 刷新所有节点的「自动」标签（<see cref="NodeTagData.autoRefresh"/>=true）：按各自逐节点条件求值，
        /// 达成即挂（单调不摘）。做定点迭代直至一轮无新增，以支撑链式解锁（A 完成→B 解锁→…）。
        /// 手动标签（如 Finished）不受影响，仅由业务主动 TrySetFinished 设置。
        /// </summary>
        public void RefreshAllNodeStates(NodeTreeData config)
        {
            if (config == null || config.nodes == null || config.tags == null) return;

            var autoTags = new List<string>();
            foreach (var t in config.tags)
                if (t != null && t.autoRefresh && !string.IsNullOrEmpty(t.tagName))
                    autoTags.Add(t.tagName);
            if (autoTags.Count == 0) return;

            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var node in config.nodes)
                {
                    if (node == null || string.IsNullOrEmpty(node.nodeId)) continue;
                    foreach (var tag in autoTags)
                    {
                        if (HasTag(node.nodeId, tag)) continue;
                        if (EvaluateTagRule(node, tag))
                        {
                            AddTag(node.nodeId, tag);
                            changed = true;
                        }
                    }
                }
            }
        }

        // 求值某节点某标签的挂载条件：无规则 / 空条件 = 无门槛（通过）。
        private bool EvaluateTagRule(NodeData node, string tag)
        {
            var rule = node.GetTagRule(tag);
            if (rule == null || rule.condition == null || rule.condition.IsEmpty) return true;
            return rule.condition.Evaluate(Context).Passed;
        }

        // ── 内部辅助 ────────────────────────────────────────────────────────────

        private NodeTagState FindState(string nodeId) => _data.nodes.Find(n => n != null && n.nodeId == nodeId);

        private NodeTagState GetOrCreateState(string nodeId)
        {
            var s = FindState(nodeId);
            if (s == null)
            {
                s = new NodeTagState { nodeId = nodeId };
                _data.nodes.Add(s);
            }
            return s;
        }

        // 从 _data 重建查询镜像（Set / Load 后调用，使镜像与 _data 一致）。
        private void RebuildSets()
        {
            _tagSets.Clear();
            foreach (var n in _data.nodes)
            {
                if (n == null || string.IsNullOrEmpty(n.nodeId)) continue;
                if (!_tagSets.TryGetValue(n.nodeId, out var set))
                {
                    set = new HashSet<string>();
                    _tagSets[n.nodeId] = set;
                }
                if (n.tags != null)
                    foreach (var t in n.tags)
                        if (!string.IsNullOrEmpty(t)) set.Add(t);
            }
        }
    }
}
