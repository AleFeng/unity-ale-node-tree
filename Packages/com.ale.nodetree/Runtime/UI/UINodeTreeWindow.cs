using System;
using System.Collections.Generic;
using Ale.Toolkit.Runtime;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Serialization;
using UnityEngine.UI;

namespace Ale.NodeTree.Runtime
{
    /// <summary>
    /// 游戏运行时节点树UI主窗口（独立 MonoBehaviour）。
    /// 负责：
    ///  - 根据所有节点的位置和尺寸自动计算并设置 nodeTreeRoot 的 Size；
    ///  - 按节点类型为节点UI维护 ToolkitGameObjectPool 对象池；
    ///  - 通过视口裁剪按需 Spawn/Despawn 节点UI；
    ///  - 为每种节点类型合并生成连线 Mesh（减少 DrawCall），
    ///    UV.x 用于边缘渐变，UV.y 用于流动效果（配合 NodeLineFlow.shader）；
    ///  - 在 LateUpdate 中按脏标记按需重建连线 Mesh；
    ///  - 运行时缩放（1.7.0 起）：滚轮以光标为锚点、滑条以视口中心为锚点，
    ///    缩的是 nodeTreeRoot 的 localScale（见 ApplyZoom 的方法注释）。
    ///  - 聚焦跳转（1.8.0 起）：FocusNode(nodeId) 把节点滚到视口正中、够不到则贴边；
    ///    聚焦到哪个节点记在全局存档里，打开窗口时自动回到那里（见 #region 聚焦）。
    /// </summary>
    public class UINodeTreeWindow : MonoBehaviour
    {
        [Header("基础配置")]
        [Tooltip("节点树配置资产：包含节点实例、节点类型定义等数据。")]
        [SerializeField] private NodeTreeData config;

        [Tooltip("节点树UI根容器（通常为 ScrollView 的 Content 节点）。\n" +
                 "运行时会在此节点下自动创建 LineContainer（连线层，最底层）\n" +
                 "和 NodeContainer（节点层，最顶层），并自动计算根容器的 Size。\n" +
                 "启用缩放时其 localScale 由本组件驱动，请勿在别处改写。")]
        [SerializeField] private RectTransform nodeTreeRoot;
        [Tooltip("节点树四周内边距（x=左, y=上, z=右, w=下）。\n" +
                 "在所有节点的外围增加留白，避免节点被 ScrollView 边缘裁剪。")]
        [SerializeField] private Vector4 nodeTreePadding = new Vector4(100f, 100f, 100f, 100f);

        [Tooltip("打开（InitTree）时自动刷新所有节点的自动状态标签（如 Unlock）：\n" +
                 "按各节点条件重算并挂上（达成即挂、单调不摘、支持链式解锁）。\n" +
                 "这是最简单直接的刷新方式；也可关闭后由业务在合适时机手动调用 RefreshAllNodeStates()。")]
        [SerializeField] private bool refreshStatesOnInit = true;

        [Tooltip("【测试用】强制解锁：InitTree 时给每个节点挂上下方列表里的标签，\n" +
                 "绕过解锁条件与存档状态，便于查看整棵树的完整结构。\n" +
                 "只往内存态里加标签，不改存档文件本身；发布前应保持关闭。")]
        [FormerlySerializedAs("unlockAllForTest")]
        [SerializeField] private bool forceUnlockForTest;

        [Tooltip("强制解锁时要挂上的标签名。\n" +
                 "留空 = 挂上标签词表（NodeTreeData.tags）里的全部标签：零配置即生效，\n" +
                 "宿主改了标签名也不会让这个开关静默失效。\n" +
                 "只想挂其中几个时再逐条填写（例如某个标签另有副作用，不该被测试开关带上）。")]
        [SerializeField] private List<string> forceUnlockTags = new List<string>();

        /// <summary>
        /// 将编辑器画布坐标系下的节点位置整体偏移到 nodeTreeRoot 局部坐标系。
        /// 由 CalcAndSetRootSize() 计算，使最顶/最左节点的边缘紧贴内边距。
        /// </summary>
        private Vector2 _nodePositionOffset;
        // 当前选中的节点 ID
        private string _selectedNodeId;

        // 视口裁剪脏标记与上次刷新时的容器世界坐标 / 屏幕尺寸（用于按需刷新，避免每帧遍历全部节点）。
        private bool    _visibilityDirty = true;
        private Vector3 _lastContainerPos;
        private Vector3 _lastContainerScale; // 上次刷新时容器世界缩放（缩放变化也触发重算）
        private Vector2 _lastScreenSize;

        // ── Unity 生命周期 ──

        private void Awake()
        {
            EnsureCamera();
            if (config) InitTree();
        }

        private void LateUpdate()
        {
            // 聚焦排在最前：它会挪动内容，下面的视口裁剪与弹窗定位同一帧就能看到新位置。
            UpdateFocus();

            if (_lineMeshDirty)
            {
                RebuildAllLineMeshes();
                _lineMeshDirty = false;
            }

            // 视口裁剪仅在容器移动/缩放（_nodeContainer 世界坐标变化）或屏幕尺寸变化时刷新，
            // 静止时不再每帧遍历全部节点。
            if (_nodeContainer)
            {
                Vector3 pos    = _nodeContainer.position;
                Vector3 scale  = _nodeContainer.lossyScale;
                Vector2 screen = new Vector2(Screen.width, Screen.height);
                // 位置、缩放（如缩放画布 localScale）或屏幕尺寸变化时才重算，静止时不遍历全部节点
                if (_visibilityDirty || pos != _lastContainerPos || scale != _lastContainerScale
                    || screen != _lastScreenSize)
                {
                    RefreshVisibility();
                    _lastContainerPos   = pos;
                    _lastContainerScale = scale;
                    _lastScreenSize     = screen;
                    _visibilityDirty    = false;
                }
            }

            // 弹窗跟随节点移动（ScrollRect 滚动 / 画布缩放），并回收淡出完毕的实例。
            // 只遍历当前激活的极少数弹窗，静止时开销可忽略。
            UpdateInfoPanels();
        }

        /// <summary>
        /// 本窗口被启用（面板从隐藏切到显示）时，回到存档里记着的聚焦节点。
        /// <para>首次激活时 Awake→InitTree 也会请求一次；请求只是排队、真正的滚动统一在 LateUpdate 里做，
        /// 同一帧内的两次请求自然合并成一次。</para>
        /// </summary>
        private void OnEnable()
        {
            if (focusOnOpen) ScrollToNode(FocusedNodeId);
        }

        /// <summary>
        /// 本窗口停用时立即收起全部信息弹窗。
        /// <para>必要性：toolkit 的补间<b>不随 GameObject 停用而停止</b>，在途的淡入会一路跑到全亮；
        /// 而 <c>LateUpdate</c> 随之停摆，轮询回收也不会再发生 —— 再次打开面板就是一片常亮的残留弹窗。
        /// 这与 1.5.0 修掉的「面板停用致弹窗常亮」是同一类问题，只是弹窗换了归属。</para>
        /// </summary>
        private void OnDisable() => HideAllNodeInfoPanels(instant: true);

        private void OnDestroy()
        {
            // 1) 归还所有激活节点克隆到各自对象池：清除 ToolkitPool.Links 静态引用，
            //    并把散落在（可能位于本组件之外的）nodeTreeRoot 下的克隆收回，随后随池一并销毁。
            foreach (var pool in _pools.Values)
                if (pool) pool.DespawnAll();
            _activeNodes.Clear();

            // 1.5) 收起并归还全部信息弹窗：DespawnAll 会触发各弹窗的 OnDespawn，
            //      在其中解绑数据并打断在途补间（补间不随停用停止，不打断会残留到下次复用）。
            HideAllNodeInfoPanels(instant: true);
            if (_infoPanelPool) _infoPanelPool.DespawnAll();
            _activeInfoPanels.Clear();

            // 2) 销毁连线材质实例与合并 Mesh（原生对象不被 GC，否则每次销毁泄漏一个/类型）。
            foreach (var mat in _lineMaterialInstances.Values)
                if (mat) Destroy(mat);
            _lineMaterialInstances.Clear();

            foreach (var cr in _lineCanvasRenderers.Values)
            {
                if (!cr) continue;
                var mesh = cr.GetMesh();
                if (mesh) Destroy(mesh);
            }
            _lineCanvasRenderers.Clear();

            // 3) 销毁本窗口在 nodeTreeRoot 下创建的容器与对象池 GameObject。
            //    nodeTreeRoot 若挂在本组件之外（如 ScrollView-Content 用法），这些子物体不会随本组件销毁，
            //    需显式清理，避免残留空层级与孤儿克隆。
            if (_nodeContainer) Destroy(_nodeContainer.gameObject);
            if (_lineContainer) Destroy(_lineContainer.gameObject);
            _nodeContainer = null;
            _lineContainer = null;

            foreach (var pool in _pools.Values)
                if (pool) Destroy(pool.gameObject);
            _pools.Clear();

            if (_infoPanelPool) Destroy(_infoPanelPool.gameObject);
            _infoPanelPool = null;

            // 只销毁本窗口自己建的弹窗层；Inspector 手动指定的层归使用者所有，不能替他销毁。
            if (_ownsInfoPanelLayer && _infoPanelLayer) Destroy(_infoPanelLayer.gameObject);
            _infoPanelLayer = null;

            // 4) 拆掉缩放接线：自己装到 Viewport 上的输入区组件销毁；滑条是宿主的东西，
            //    不能留着一条指向已销毁窗口的订阅。
            ReleaseZoomArea();
            if (_hookedZoomSlider)
            {
                _hookedZoomSlider.onValueChanged.RemoveListener(OnZoomSliderChanged);
                _hookedZoomSlider = null;
            }
        }

        #region 公开接口
        /// <summary>
        /// 初始化整棵节点树UI：
        /// 1. 校验配置数据；2. 创建容器；3. 计算并设置根容器 Size；
        /// 4. 初始化对象池；5. 初始化连线 Mesh 渲染器；6. 标记连线脏。
        /// configOverride 不为 null 时替换当前配置资产。
        /// </summary>
        public void InitTree(NodeTreeData configOverride = null)
        {
            if (configOverride) config = configOverride;
            if (!config)
            {
                Debug.LogWarning("[UINodeTreeWindow] config（NodeTreeData）未赋值，无法初始化节点树。", this);
                return;
            }

            config.InvalidateLookup(); // 重建查找缓存，确保反映最新（或切换后的）配置数据
            ValidateConfig();
            EnsureContainers();
            CalcAndSetRootSize(); // 计算 sizeDelta 与节点偏移量（依赖 EnsureContainers 已执行）
            EnsureCamera();
            // 缩放：装滚轮输入区、接滑条，随后落一次倍率
            EnsureZoomInput();
            EnsureZoomSlider();
            ApplyInitialZoom();
            InitPools();
            // 先建池再建弹窗层：池对象也挂在本窗口下，反过来会把弹窗层挤出末位
            InitInfoPanelPool();
            EnsureInfoPanelLayer();
            InitLineMeshRenderers();
            _lineMeshDirty   = true;
            _visibilityDirty = true; // 强制下一帧刷新一次可见性

            // 【测试用】强制解锁。放在状态刷新之前，链式条件（NodeUnlocked / NodeFinished 等）
            // 能立即看到这些标签。
            if (forceUnlockForTest) ApplyForceUnlockTags();

            // 打开时刷新所有节点的自动状态标签（最简单直接的刷新方式）
            if (refreshStatesOnInit)
                NodeTreeSaveDataManager.Instance.RefreshAllNodeStates(config);

            // 回到存档里记着的聚焦节点。这里只排队：此刻 ScrollRect 的布局尚未重建，
            // 当场算边界会算在旧尺寸上，真正的滚动交给 LateUpdate。
            if (focusOnOpen) ScrollToNode(FocusedNodeId);
        }

        /// <summary>
        /// 【测试用】给每个节点挂上强制解锁标签，绕过解锁条件与存档状态。
        ///
        /// <para><b>挂哪些标签由 <c>forceUnlockTags</c> 决定，留空则挂词表里的全部标签。</b>
        /// 「留空即全挂」是刻意的默认：节点能不能进由宿主说了算，而宿主常常用自己定义的标签来判
        /// （如「本周目读完」「跨周目读过」）。若默认只挂 <see cref="NodeTreeTags.Unlock"/>，
        /// 那类宿主勾上开关会毫无反应——一个测试开关最不该有的表现就是「点了没动静」。</para>
        ///
        /// <para>只往内存态里加标签，不写存档文件。</para>
        /// </summary>
        private void ApplyForceUnlockTags()
        {
            var save = NodeTreeSaveDataManager.Instance;
            var useVocabulary = forceUnlockTags == null || forceUnlockTags.Count == 0;

            foreach (var node in config.nodes)
            {
                if (node == null || string.IsNullOrEmpty(node.nodeId)) continue;

                if (!useVocabulary)
                {
                    // 显式配了就严格照配的来：写了几个挂几个，不替使用者补
                    foreach (var tagName in forceUnlockTags)
                        if (!string.IsNullOrEmpty(tagName)) save.AddTag(node.nodeId, tagName);
                    continue;
                }

                // Unlock 无条件挂：词表被改过、没有这一项的工程也要保持既有行为
                save.AddTag(node.nodeId, NodeTreeTags.Unlock);
                if (config.tags == null) continue;
                foreach (var nodeTagData in config.tags)
                    if (nodeTagData != null && !string.IsNullOrEmpty(nodeTagData.tagName))
                        save.AddTag(node.nodeId, nodeTagData.tagName);
            }
        }

        /// <summary>
        /// 刷新所有节点的自动状态标签（转调 <see cref="NodeTreeSaveDataManager.RefreshAllNodeStates"/>）。
        /// 供业务在合适时机（如打开面板、加载存档后）手动触发；InitTree 亦会按 refreshStatesOnInit 自动调用。
        /// </summary>
        public void RefreshAllNodeStates()
        {
            if (config) NodeTreeSaveDataManager.Instance.RefreshAllNodeStates(config);
        }

        /// <summary>
        /// 选中指定节点。取消前一个选中节点的高亮，并通知新节点被选中。
        /// 若传入相同 nodeId 则无操作。
        /// </summary>
        public void SelectNode(string nodeId)
        {
            if (_selectedNodeId == nodeId) return;

            // _selectedNodeId 初始为 null，Dictionary.TryGetValue(null) 会抛 ArgumentNullException，
            // 故先判空再查激活列表。
            if (!string.IsNullOrEmpty(_selectedNodeId)
                && _activeNodes.TryGetValue(_selectedNodeId, out var prev))
                prev.OnNodeDeselected();

            _selectedNodeId = nodeId;

            if (!string.IsNullOrEmpty(_selectedNodeId)
                && _activeNodes.TryGetValue(_selectedNodeId, out var next))
                next.OnNodeSelected();
        }
        
        /// <summary>
        /// 将节点的编辑器画布坐标（已加 _nodePositionOffset）转换为连线 Mesh 顶点局部坐标。
        /// LineContainer 和 NodeContainer 均以 stretch 模式附着于 nodeTreeRoot，
        /// 因此三者局部坐标系完全一致，直接使用偏移后的 UI 坐标即可。
        /// </summary>
        private Vector3 NodeDataToLineLocalPos(NodeData node)
        {
            return new Vector3(
                node.position.x + _nodePositionOffset.x,
                node.position.y + _nodePositionOffset.y,
                0f);
        }
        #endregion
        
        #region 初始化
        // 两者均使用 RectTransform stretch 模式，自动跟随 nodeTreeRoot 的 Size 变化。
        private RectTransform _lineContainer; // 连线 Mesh 层，firstSibling（渲染在节点之下）
        private RectTransform _nodeContainer; // 节点 UI 层，lastSibling（渲染在连线之上）
        private Canvas        _rootCanvas;    // 所属 Canvas（缓存）：视口裁剪据其渲染模式选相机
        
        /// <summary>
        /// 确保 LineContainer 和 NodeContainer 已在 nodeTreeRoot 下创建。
        /// 两者均挂载 RectTransform 并设置为 stretch 模式，自动适应 nodeTreeRoot 的 Size。
        /// 层级顺序：LineContainer（firstSibling）在下，NodeContainer（lastSibling）在上。
        /// </summary>
        private void EnsureContainers()
        {
            if (!nodeTreeRoot) return;

            // ── 连线容器（最先渲染，在节点之下）──
            var lineT = nodeTreeRoot.Find("LineContainer");
            if (lineT)
            {
                // 已存在：确保有 RectTransform 组件
                _lineContainer = lineT.GetComponent<RectTransform>()
                              ?? lineT.gameObject.AddComponent<RectTransform>();
            }
            else
            {
                var go = new GameObject("LineContainer");
                _lineContainer = go.AddComponent<RectTransform>();
                _lineContainer.SetParent(nodeTreeRoot, false);
                _lineContainer.SetAsFirstSibling();
            }
            // stretch 模式：锚点铺满父容器，自动跟随 nodeTreeRoot.sizeDelta 变化
            // pivot=(0,0) 使局部坐标原点位于左下角，与节点 anchoredPosition 坐标系保持一致
            _lineContainer.pivot     = Vector2.zero;
            _lineContainer.anchorMin = Vector2.zero;
            _lineContainer.anchorMax = Vector2.one;
            _lineContainer.offsetMin = Vector2.zero;
            _lineContainer.offsetMax = Vector2.zero;

            // ── 节点容器（最后渲染，在连线之上）──
            var nodeT = nodeTreeRoot.Find("NodeContainer");
            if (nodeT)
            {
                _nodeContainer = nodeT.GetComponent<RectTransform>()
                              ?? nodeT.gameObject.AddComponent<RectTransform>();
            }
            else
            {
                var go = new GameObject("NodeContainer");
                _nodeContainer = go.AddComponent<RectTransform>();
                _nodeContainer.SetParent(nodeTreeRoot, false);
                _nodeContainer.SetAsLastSibling();
            }
            // stretch 模式
            // pivot=(0,0) 使局部坐标原点位于左下角，与节点 anchoredPosition 坐标系保持一致
            _nodeContainer.pivot     = Vector2.zero;
            _nodeContainer.anchorMin = Vector2.zero;
            _nodeContainer.anchorMax = Vector2.one;
            _nodeContainer.offsetMin = Vector2.zero;
            _nodeContainer.offsetMax = Vector2.zero;

            // 缓存所属 Canvas：视口裁剪据其渲染模式选择相机（Overlay=null，Camera/World=worldCamera）
            _rootCanvas = _nodeContainer.GetComponentInParent<Canvas>();
        }

        /// <summary>
        /// 遍历所有节点，计算其在编辑器画布坐标系中的总包围盒，
        /// 加上四周内边距后设置 nodeTreeRoot.sizeDelta，
        /// 同时计算 _nodePositionOffset（使各节点在 nodeTreeRoot 局部空间内正确排布）。
        ///
        /// nodeTreePadding 布局：x=左, y=上, z=右, w=下。
        /// 偏移量 = (-minX + padLeft, -minY + padTop)，
        /// 使最小包围盒的左上角节点从内边距起始位置开始。
        /// </summary>
        private void CalcAndSetRootSize()
        {
            if (!nodeTreeRoot || config == null
                || config.nodes == null || config.nodes.Count == 0)
            {
                _nodePositionOffset = Vector2.zero;
                return;
            }

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            bool  anyProcessed = false;

            foreach (var node in config.nodes)
            {
                if (node == null) continue;
                var nodeType = config.GetNodeType(node.nodeTypeRef);
                Vector2 size  = nodeType?.resolution ?? new Vector2(80f, 80f);
                float   halfW = size.x * 0.5f;
                float   halfH = size.y * 0.5f;

                minX = Mathf.Min(minX, node.position.x - halfW);
                maxX = Mathf.Max(maxX, node.position.x + halfW);
                minY = Mathf.Min(minY, node.position.y - halfH);
                maxY = Mathf.Max(maxY, node.position.y + halfH);
                anyProcessed = true;
            }

            // 列表非空但所有节点均为 null：无有效包围盒（minX/maxX 仍为极值），
            // 继续计算会得到垃圾 sizeDelta，故回落为零偏移并直接返回。
            if (!anyProcessed)
            {
                _nodePositionOffset = Vector2.zero;
                return;
            }

            // nodeTreePadding: x=左, y=上, z=右, w=下
            float padL = nodeTreePadding.x, padT = nodeTreePadding.y;
            float padR = nodeTreePadding.z, padB = nodeTreePadding.w;

            float contentW = (maxX - minX) + padL + padR;
            float contentH = (maxY - minY) + padT + padB;
            nodeTreeRoot.sizeDelta = new Vector2(contentW, contentH);

            // 整体偏移量：使最小包围盒的边缘紧贴内边距。
            // Unity UI 中 Y 轴向上，minX/minY 对应包围盒的左/下边缘，
            // 因此 X 偏移对齐左边距（padL），Y 偏移对齐下边距（padB）。
            _nodePositionOffset = new Vector2(-minX + padL, -minY + padB);
        }

        /// <summary>
        /// 确保 uiCamera 已赋值：
        /// 1. Inspector 已手动指定 → 直接使用；
        /// 2. 向上查找父级 Canvas 的 worldCamera；
        /// 3. 回落 Camera.main。
        /// </summary>
        private void EnsureCamera()
        {
            if (uiCamera) return;

            var canvas = GetComponentInParent<Canvas>();
            if (canvas && canvas.worldCamera)
            {
                uiCamera = canvas.worldCamera;
                return;
            }

            uiCamera = Camera.main;
        }
        
        #region 配置数据校验
        /// <summary>
        /// 在 InitTree 开始时对 config 进行完整性校验，发现问题时输出 LogWarning。
        /// 校验范围：根容器、节点类型列表、节点实例列表（含子节点引用）。
        /// </summary>
        private void ValidateConfig()
        {
            string cfgName = $"[UINodeTreeWindow ({config.name})]";

            if (!nodeTreeRoot)
                Debug.LogWarning($"{cfgName} nodeTreeRoot 未赋值，节点UI将无法正确挂载。", this);

            if (config.nodeTypes == null || config.nodeTypes.Count == 0)
            {
                Debug.LogWarning($"{cfgName} 未定义任何节点类型（nodeTypes 为空），所有节点将无法显示。", this);
            }
            else
            {
                var typeNameSet = new HashSet<string>();
                for (int i = 0; i < config.nodeTypes.Count; i++)
                {
                    var t = config.nodeTypes[i];
                    if (t == null) { Debug.LogWarning($"{cfgName} nodeTypes[{i}] 为 null，已跳过。", this); continue; }

                    if (string.IsNullOrEmpty(t.typeName))
                        Debug.LogWarning($"{cfgName} nodeTypes[{i}] 的 typeName 为空，将导致类型无法被节点引用。", this);
                    else if (!typeNameSet.Add(t.typeName))
                        Debug.LogWarning($"{cfgName} 节点类型 typeName 重复：\"{t.typeName}\"（index {i}）。", this);

                    if (!t.uiPrefab)
                        Debug.LogWarning($"{cfgName} 节点类型 \"{t.typeName}\" 未设置 uiPrefab，该类型节点无法 Spawn。", this);

                    if (t.line == null)
                        Debug.LogWarning($"{cfgName} 节点类型 \"{t.typeName}\" 未配置连线样式（line 为 null）。", this);
                    else if (!t.line.material)
                        Debug.LogWarning($"{cfgName} 节点类型 \"{t.typeName}\" 的连线材质未赋值，连线将不会渲染。", this);
                }
            }

            if (config.nodes == null || config.nodes.Count == 0)
            {
                Debug.LogWarning($"{cfgName} 节点列表（nodes）为空，节点树中没有任何节点。", this);
                return;
            }

            var allNodeIds = new HashSet<string>();
            foreach (var n in config.nodes)
                if (n != null && !string.IsNullOrEmpty(n.nodeId))
                    allNodeIds.Add(n.nodeId);

            var nodeIdSet = new HashSet<string>();
            for (int i = 0; i < config.nodes.Count; i++)
            {
                var n = config.nodes[i];
                if (n == null) { Debug.LogWarning($"{cfgName} nodes[{i}] 为 null，已跳过。", this); continue; }

                if (string.IsNullOrEmpty(n.nodeId))
                    Debug.LogWarning($"{cfgName} nodes[{i}] 的 nodeId 为空。", this);
                else if (!nodeIdSet.Add(n.nodeId))
                    Debug.LogWarning($"{cfgName} 节点 nodeId 重复：\"{n.nodeId}\"（index {i}）。", this);

                if (string.IsNullOrEmpty(n.nodeTypeRef))
                    Debug.LogWarning($"{cfgName} 节点 \"{n.nodeId}\" 未指定节点类型（nodeTypeRef 为空）。", this);
                else if (config.GetNodeType(n.nodeTypeRef) == null)
                    Debug.LogWarning($"{cfgName} 节点 \"{n.nodeId}\" 的 nodeTypeRef \"{n.nodeTypeRef}\" 在类型列表中不存在。", this);

                if (n.childNodeIds != null)
                {
                    for (int ci = 0; ci < n.childNodeIds.Count; ci++)
                    {
                        var childId = n.childNodeIds[ci];
                        if (string.IsNullOrEmpty(childId))
                            Debug.LogWarning($"{cfgName} 节点 \"{n.nodeId}\" 的 childNodeIds[{ci}] 为空字符串。", this);
                        else if (childId == n.nodeId)
                            Debug.LogWarning($"{cfgName} 节点 \"{n.nodeId}\" 的 childNodeIds[{ci}] 指向自身（自引用）。", this);
                        else if (!allNodeIds.Contains(childId))
                            Debug.LogWarning($"{cfgName} 节点 \"{n.nodeId}\" 的子节点 ID \"{childId}\" 在节点列表中不存在。", this);
                    }
                }
            }
        }
        #endregion
        #endregion
        
        #region 节点
        // 对象池：key = typeName
        private readonly Dictionary<string, ToolkitGameObjectPool> _pools
            = new Dictionary<string, ToolkitGameObjectPool>();

        /// <summary>
        /// 根据配置中的节点类型定义初始化各类型的 ToolkitGameObjectPool。
        /// 同时清理已存在的激活节点。
        /// </summary>
        private void InitPools()
        {
            // 销毁旧对象池 GameObject（连同其池内非激活克隆），避免重复 InitTree 累积孤儿层级。
            // DespawnAll 仅把激活克隆归还池、不销毁 Pool_* 对象本身，故需显式 Destroy。
            foreach (var pool in _pools.Values)
            {
                if (!pool) continue;
                pool.DespawnAll();
                Destroy(pool.gameObject);
            }
            _pools.Clear();
            _activeNodes.Clear();

            if (config.nodeTypes == null) return;

            foreach (var nodeType in config.nodeTypes)
            {
                // 跳过坏条目（null 类型 / 空 typeName），避免 Dictionary 空键抛异常中断 InitTree
                if (nodeType == null || string.IsNullOrEmpty(nodeType.typeName)) continue;
                if (!nodeType.uiPrefab) continue;
                if (_pools.ContainsKey(nodeType.typeName)) continue;

                var poolGo = new GameObject($"Pool_{nodeType.typeName}");
                poolGo.transform.SetParent(transform);
                var pool = poolGo.AddComponent<ToolkitGameObjectPool>();
                pool.Prefab        = nodeType.uiPrefab;
                pool.Notification  = ToolkitGameObjectPool.PoolNotificationType.IPoolable;
                pool.Preload       = 3;
                _pools[nodeType.typeName] = pool;
            }
        }

        /// <summary>
        /// 从对应类型的对象池 Spawn 一个节点UI，绑定数据并设置 RectTransform 位置。
        /// anchoredPosition = 节点画布坐标 + _nodePositionOffset，使坐标系与 nodeTreeRoot 一致。
        /// nodeData.nodeTypeRef 在 _pools 中不存在时返回 null。
        /// </summary>
        private void SpawnNode(NodeData nodeData)
        {
            // 空节点 / 空 nodeId / 空 nodeTypeRef 直接跳过（后者会令 Dictionary 空键抛异常）
            if (nodeData == null || string.IsNullOrEmpty(nodeData.nodeId)
                || string.IsNullOrEmpty(nodeData.nodeTypeRef)) return;
            if (!_pools.TryGetValue(nodeData.nodeTypeRef, out var pool)) return;

            var parent = _nodeContainer ? (Transform)_nodeContainer : nodeTreeRoot;
            var nodeInstance = pool.Spawn(Vector3.zero, Quaternion.identity, parent);
            if (!nodeInstance) return;

            var nodeUI = nodeInstance.GetComponent<UINodeBase>();
            if (!nodeUI)
            {
                // 预制体缺少 UINodeBase 组件：立即归还实例，避免激活实例泄漏且永不再被裁剪。
                ToolkitPool.Despawn(nodeInstance);
                return;
            }

            var nodeType = config.GetNodeType(nodeData.nodeTypeRef);

            // 先注入回指再绑定：OnBindData 是虚方法，子类可能在其中就要用到窗口
            nodeUI.OwnerWindow = this;
            nodeUI.OnBindData(nodeData, nodeType);

            // anchoredPosition = 节点画布坐标 + 整体偏移量
            // 偏移量由 CalcAndSetRootSize() 计算，确保所有节点位于 nodeTreeRoot 范围内
            if (nodeInstance.TryGetComponent<RectTransform>(out var rt))
            {
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.zero;
                rt.anchoredPosition = nodeData.position + _nodePositionOffset;
            }

            _activeNodes[nodeData.nodeId] = nodeUI;

            if (nodeData.nodeId == _selectedNodeId)
                nodeUI.OnNodeSelected();
        }

        /// <summary>
        /// 将指定节点UI归还到对象池，并从激活列表中移除。
        /// </summary>
        private void DespawnNode(string nodeId)
        {
            if (!_activeNodes.TryGetValue(nodeId, out var nodeUI)) return;

            // 节点被视口裁掉，其弹窗不能继续留在屏上
            HideNodeInfoPanel(nodeId);

            // Despawn 会同步触发 OnDespawn → OnUnbindData，其中仍要用 OwnerWindow 收弹窗，故归还后再清
            ToolkitPool.Despawn(nodeUI.gameObject);
            nodeUI.OwnerWindow = null;
            _activeNodes.Remove(nodeId);
        }
        #endregion
        
        #region 信息弹窗
        [Header("信息弹窗")]
        [Tooltip("信息弹窗预制体（需挂 UINodeInfoPanel）。留空则整套弹窗功能静默关闭。\n" +
                 "弹窗由本窗口统一用对象池管理，不再由每个节点预制体各挂一份。")]
        [SerializeField] private UINodeInfoPanel infoPanelPrefab;

        [Tooltip("弹窗相对【节点中心】的偏移（节点树容器单位，Y 轴向上）。\n" +
                 "默认 (0, 120)：节点默认尺寸 100×100，即悬于节点上边缘之上 70，弹窗在节点上方。\n" +
                 "填的是【缩放 100% 时】的值：偏移随缩放同比缩放，缩小视口时弹窗会跟着靠近变小的节点。\n" +
                 "弹窗【自身尺寸】不受缩放影响 —— 它挂在不参与缩放的弹窗层上。\n\n" +
                 "⚠ 这个点落在弹窗【自身的 Pivot】上。因为弹窗尺寸不缩放，Pivot 取中心时，" +
                 "那固定的半个高度会在低倍率下盖住节点；请把 Pivot 放在【朝向节点的那条边】上" +
                 "（弹窗在节点上方 → 底边中心 (0.5, 0)）。")]
        [SerializeField] private Vector2 infoPanelOffset = new Vector2(0f, 120f);

        [Tooltip("弹窗所在的层。留空则在本窗口下自动创建 InfoPanelLayer（最后一个兄弟，压在 ScrollView 之上）。\n" +
                 "手动指定时务必选在 ScrollView 的 Viewport 之外，否则弹窗会被其 Mask 裁剪。")]
        [SerializeField] private RectTransform infoPanelLayer;

        [Tooltip("弹窗对象池的预热数量，默认 2（同时显示多个弹窗时才会用到更多）。")]
        [SerializeField] private int infoPanelPreload = 2;

        // 弹窗对象池：全窗口共用一个预制体，故只需一个池。
        private ToolkitGameObjectPool _infoPanelPool;

        // 运行时实际使用的弹窗层，以及它是否由本窗口创建（决定销毁时是否该动它）。
        private RectTransform _infoPanelLayer;
        private bool          _ownsInfoPanelLayer;

        // 当前激活（显示中或正在淡出）的弹窗。数量极少（通常 0~2），用 List 顺序查找即可，
        // 也便于回收时倒序遍历原地移除。
        private readonly List<UINodeInfoPanel> _activeInfoPanels = new List<UINodeInfoPanel>();

        /// <summary>
        /// 确保弹窗层就绪：Inspector 指定了就用指定的，否则在本窗口下自动创建 <c>InfoPanelLayer</c>。
        ///
        /// <para><b>为什么必须在 ScrollView 之外</b>：弹窗若挂在 <c>nodeTreeRoot</c>（Content）下，
        /// 一来会被 Viewport 的 <c>Mask</c> 在视口边缘切掉，二来又回到了「渲染顺序跟着节点兄弟序走、
        /// 被后 Spawn 的节点盖住」的老问题 —— 这正是把弹窗从节点里搬出来要解决的两件事。</para>
        ///
        /// <para>层的 <c>pivot</c> 取 (0.5, 0.5) 并铺满父级，使弹窗（anchor 亦为 0.5）的
        /// <c>localPosition</c> 与 <c>anchoredPosition</c> 等价，定位时只写 <c>localPosition</c> 即可。</para>
        /// </summary>
        private void EnsureInfoPanelLayer()
        {
            // Inspector 显式指定：直接采用，且不视为本窗口所有。
            if (infoPanelLayer)
            {
                _infoPanelLayer     = infoPanelLayer;
                _ownsInfoPanelLayer = false;
                return;
            }

            if (_infoPanelLayer && _ownsInfoPanelLayer)
            {
                _infoPanelLayer.SetAsLastSibling(); // 复用路径也重排，见方法末尾
                return;
            }

            var parent = transform as RectTransform;
            if (!parent)
            {
                Debug.LogWarning(
                    "[UINodeTreeWindow] 本组件不在 RectTransform 上，无法自动创建弹窗层，" +
                    "已回落到 nodeTreeRoot —— 弹窗会被 ScrollView 的 Mask 裁剪。" +
                    "请手动指定 infoPanelLayer 到 Viewport 之外的某个 RectTransform。", this);
                parent = nodeTreeRoot;
            }
            if (!parent) return;

            var existing = parent.Find("InfoPanelLayer");
            if (existing)
            {
                // 不能写成 GetComponent<T>() ?? AddComponent<T>()：组件缺失时 GetComponent 返回的是
                // Unity 的"伪 null"包装对象，而 ?? 只看引用 null、不走 UnityEngine.Object 的 == 重载，
                // 于是会短路成那个伪 null，随后一用就抛 MissingComponentException。
                _infoPanelLayer = existing.GetComponent<RectTransform>();
                if (!_infoPanelLayer) _infoPanelLayer = existing.gameObject.AddComponent<RectTransform>();
            }
            else
            {
                var go = new GameObject("InfoPanelLayer");
                _infoPanelLayer = go.AddComponent<RectTransform>();
                _infoPanelLayer.SetParent(parent, false);
            }
            _ownsInfoPanelLayer = true;

            // 铺满父级；pivot 居中，见方法注释
            _infoPanelLayer.pivot     = new Vector2(0.5f, 0.5f);
            _infoPanelLayer.anchorMin = Vector2.zero;
            _infoPanelLayer.anchorMax = Vector2.one;
            _infoPanelLayer.offsetMin = Vector2.zero;
            _infoPanelLayer.offsetMax = Vector2.zero;
            // 压在 ScrollView 之上。对象池 GameObject 也挂在本窗口下，但它们不渲染任何东西，
            // 其池内克隆在取用时会被改挂到本层，故它们的兄弟序无关紧要。
            _infoPanelLayer.SetAsLastSibling();

            // 整层不阻挡射线：各弹窗自身也会关，这里再兜一道，防止子类改坏了单个弹窗的设置后
            // 弹窗挡住光标 —— 那会造成 PointerExit / PointerEnter 反复互触的闪烁死循环。
            var layerGroup = _infoPanelLayer.GetComponent<CanvasGroup>();
            if (!layerGroup) layerGroup = _infoPanelLayer.gameObject.AddComponent<CanvasGroup>();
            layerGroup.blocksRaycasts = false;
        }

        /// <summary>
        /// 初始化弹窗对象池。与 <see cref="InitPools"/> 同构：先清旧池（连同池内非激活克隆），
        /// 避免重复 <see cref="InitTree"/> 累积孤儿层级。未配置 <c>infoPanelPrefab</c> 时直接返回。
        /// </summary>
        private void InitInfoPanelPool()
        {
            if (_infoPanelPool)
            {
                _infoPanelPool.DespawnAll(); // 触发各弹窗 OnDespawn：解绑数据 + 打断在途补间
                Destroy(_infoPanelPool.gameObject);
                _infoPanelPool = null;
            }
            _activeInfoPanels.Clear();

            if (!infoPanelPrefab) return;

            var poolGo = new GameObject("Pool_InfoPanel");
            poolGo.transform.SetParent(transform);
            _infoPanelPool = poolGo.AddComponent<ToolkitGameObjectPool>();
            _infoPanelPool.Prefab       = infoPanelPrefab.gameObject;
            _infoPanelPool.Notification = ToolkitGameObjectPool.PoolNotificationType.IPoolable;
            _infoPanelPool.Preload      = Mathf.Max(0, infoPanelPreload);
        }

        /// <summary>
        /// 显示指定节点的信息弹窗并淡入。已在显示（或正在淡出）的节点复用同一实例，不会重复取用。
        /// <para>悬停时由 <see cref="UINodeBase"/> 转调；也可由外部直接调用，
        /// 例如「把某条路径上的几个节点的弹窗一起钉住」。</para>
        /// <para><b>描述为空的节点不弹</b>：见 <see cref="HasInfoPanelText"/>。</para>
        /// </summary>
        /// <param name="nodeId">节点 ID。</param>
        /// <returns>
        /// 该节点的弹窗实例；未配置预制体 / 弹窗层缺失 / 节点不存在 / <b>节点描述为空</b>时返回 null。
        /// </returns>
        public UINodeInfoPanel ShowNodeInfoPanel(string nodeId)
        {
            if (string.IsNullOrEmpty(nodeId) || !config) return null;

            var node = config.GetNode(nodeId);
            if (node == null) return null;

            // 描述为空就别弹：一个只有内边距的空框既给不出信息，又会挡住下面的节点。
            // 已经弹出来的也要收回去 —— 覆盖「描述在运行时被清空后又悬停一次」这条路径。
            if (!HasInfoPanelText(node))
            {
                HideNodeInfoPanel(nodeId);
                return null;
            }

            var panel = FindInfoPanel(nodeId);
            if (!panel)
            {
                if (!_infoPanelPool || !_infoPanelLayer) return null;

                var clone = _infoPanelPool.Spawn(Vector3.zero, Quaternion.identity, _infoPanelLayer);
                if (!clone) return null;

                panel = clone.GetComponent<UINodeInfoPanel>();
                if (!panel)
                {
                    // 预制体缺少 UINodeInfoPanel：立即归还，避免激活实例泄漏且永不被回收。
                    ToolkitPool.Despawn(clone);
                    return null;
                }
                panel.OwnerWindow = this; // Bind 要经窗口按标签取描述，见 ResolveNodeDescText
                _activeInfoPanels.Add(panel);
            }

            panel.Bind(node, config.GetNodeType(node.nodeTypeRef));
            PositionInfoPanel(panel);
            if (panel.Rect) panel.Rect.SetAsLastSibling(); // 后显示的压在最上
            panel.Show();
            return panel;
        }

        /// <summary>
        /// 隐藏指定节点的信息弹窗（淡出）。
        /// <para><b>不在此归还对象池</b>：实例留在激活列表里，等 <see cref="UpdateInfoPanels"/> 轮询到
        /// 淡出结束（<see cref="UINodeInfoPanel.IsRecyclable"/>）再回收。这样淡出途中重新悬停能直接
        /// 复用同一实例淡回去，不必处理「淡出完成回调」与「新的显示请求」互相打架。</para>
        /// </summary>
        public void HideNodeInfoPanel(string nodeId)
        {
            var panel = FindInfoPanel(nodeId);
            if (panel) panel.Hide();
        }

        /// <summary>
        /// 隐藏全部信息弹窗。<paramref name="instant"/> 为 true 时瞬间收起并<b>立即</b>回收 ——
        /// 停用 / 销毁路径必须用它，那之后 <c>LateUpdate</c> 不会再来做轮询回收了。
        /// </summary>
        public void HideAllNodeInfoPanels(bool instant = false)
        {
            for (int i = 0; i < _activeInfoPanels.Count; i++)
                if (_activeInfoPanels[i]) _activeInfoPanels[i].Hide(instant);

            if (instant) UpdateInfoPanels();
        }

        /// <summary>
        /// 逐帧维护激活弹窗：回收淡出完毕的，其余重新定位以跟随节点。
        /// <para><b>回收走轮询而非补间的完成回调</b>：完成回调在「时长 ≤ 0」与「Kill(true)」两条路径上是
        /// <b>同步</b>触发的，若在其中归还对象池并改动 <see cref="_activeInfoPanels"/>，
        /// 就会在 <see cref="HideAllNodeInfoPanels"/> 的遍历中途改集合。轮询模型下集合只在这一处被改。</para>
        /// </summary>
        private void UpdateInfoPanels()
        {
            // 倒序：原地移除不影响尚未遍历到的下标
            for (int i = _activeInfoPanels.Count - 1; i >= 0; i--)
            {
                var panel = _activeInfoPanels[i];
                if (!panel) { _activeInfoPanels.RemoveAt(i); continue; }

                if (panel.IsRecyclable)
                {
                    _activeInfoPanels.RemoveAt(i);
                    ToolkitPool.Despawn(panel.gameObject);
                    continue;
                }

                PositionInfoPanel(panel);
            }
        }

        /// <summary>
        /// 把弹窗摆到其绑定节点的<b>中心</b>再加上 <see cref="infoPanelOffset"/>。
        ///
        /// <para>换算走「节点容器局部 → 世界 → 弹窗层局部」：两个 Transform 同处一个 Canvas，
        /// 因此<b>无需相机、无需屏幕坐标往返</b>，对 Overlay / Camera / World 三种 RenderMode 一律成立。</para>
        ///
        /// <para><b>偏移在节点容器空间叠加</b>（而非换算完之后再加到弹窗层空间），于是它<b>随缩放同比缩放</b> ——
        /// 容器的 <c>localScale</c> 就是当前倍率（见 <see cref="ApplyZoom"/>），换算链天然把倍率算了进去，
        /// 不必显式乘 <see cref="Zoom"/>。<c>infoPanelOffset</c> 配的因此是「缩放 100% 时」的向量。</para>
        ///
        /// <para>缩小视口时节点也在变小，固定偏移会让弹窗飘在远处、和它指向的节点对不上，
        /// 所以偏移必须跟着缩。但弹窗<b>自身尺寸</b>仍不缩 —— 它挂在弹窗层上，而弹窗层不在缩放链里。
        /// 这是有意为之：弹窗是给人读的，不该跟着缩到看不清。</para>
        ///
        /// <para>节点坐标（<c>NodeData.position</c>）本身就是节点<b>中心</b>，故无需再按节点尺寸折算。</para>
        ///
        /// <para><b>算出来的这个点落在弹窗自身的 Pivot 上</b> —— 本方法写的是 <c>localPosition</c>，
        /// 而 RectTransform 的 <c>localPosition</c> 定位的就是它的轴心。于是 Pivot 选在哪，
        /// 直接决定了弹窗的哪个部位对准这个点。</para>
        ///
        /// <para><b>Pivot 应取「朝向节点的那条边」</b>（弹窗在节点上方 → 底边中心 <c>(0.5, 0)</c>）：
        /// 弹窗尺寸不随缩放变化，若 Pivot 取中心，就有<b>固定的</b>半个高度从锚点往节点方向伸出去 ——
        /// 而锚点到节点的距离是随缩放缩小的，低倍率下那半个高度必然盖住节点。
        /// 取边界 Pivot 后，<c>infoPanelOffset.y</c> 的含义变成「节点中心到弹窗下边缘的距离」，
        /// 它与节点半高<b>同步按缩放缩放</b>，两者比例恒定，于是「会不会遮住节点」在任何倍率下结论一致。</para>
        /// </summary>
        private void PositionInfoPanel(UINodeInfoPanel panel)
        {
            if (!panel || !panel.Rect || !_nodeContainer || !_infoPanelLayer) return;

            var node = panel.BoundNode;
            if (node == null) return;

            Vector3 local = new Vector3(node.position.x + _nodePositionOffset.x + infoPanelOffset.x,
                                        node.position.y + _nodePositionOffset.y + infoPanelOffset.y, 0f);
            Vector3 world = _nodeContainer.TransformPoint(local);

            panel.Rect.localPosition = _infoPanelLayer.InverseTransformPoint(world);
        }

        /// <summary>
        /// 节点此刻该显示的描述文本：按节点挂着的状态标签选（标签规则里写的描述优先，
        /// 都没写时用 <see cref="NodeData.nodeDesc"/>），规则见 <see cref="NodeData.ResolveDescText"/>。
        /// 节点上的描述文字、信息弹窗与「描述为空不弹」三处共用这一个入口。
        /// </summary>
        public string ResolveNodeDescText(NodeData node)
            => node != null ? node.ResolveDescText(config, NodeTreeSaveDataManager.Instance) : string.Empty;

        /// <summary>
        /// 节点是否有可显示的描述文本。<see cref="ShowNodeInfoPanel"/> 在取用实例<b>之前</b>调用，
        /// 为 false 就完全不弹（不占池、不建实例）。
        ///
        /// <para>取 <see cref="ResolveNodeDescText"/> 的结果 —— 按节点挂着的状态标签选出的描述，
        /// 启用 toolkit 本地化时是当前语言的译文，否则是纯文本 fallback。
        /// 所以只给某个标签写描述、<c>nodeDesc</c> 留空，就能做到「挂上该标签前不弹」（如未读的剧情节点）。</para>
        ///
        /// <para>纯空白（全是空格 / 换行）与空串<b>同等对待</b>：它们在观感上没有区别，却同样会弹出一个
        /// 只有内边距的空框。</para>
        ///
        /// <para>⚠ 判据只看描述。若弹窗的文案<b>不是</b>由它驱动（例如挂
        /// <c>LocalizeStringEvent</c> 显示固定文本），那么节点的描述仍需填写，否则一律不弹。</para>
        /// </summary>
        private bool HasInfoPanelText(NodeData node)
            => node != null && !string.IsNullOrWhiteSpace(ResolveNodeDescText(node));

        /// <summary>在激活弹窗中按节点 ID 查找；没有则返回 null。数量极少，顺序查找即可。</summary>
        private UINodeInfoPanel FindInfoPanel(string nodeId)
        {
            for (int i = 0; i < _activeInfoPanels.Count; i++)
            {
                var panel = _activeInfoPanels[i];
                if (panel && panel.BoundNode != null && panel.BoundNode.nodeId == nodeId)
                    return panel;
            }
            return null;
        }
        #endregion

        #region 节点连线
        // 连线 Mesh：key = typeName
        // 使用 CanvasRenderer 而非 MeshFilter/MeshRenderer，才能在 Canvas 中正确渲染。
        private readonly Dictionary<string, CanvasRenderer> _lineCanvasRenderers   = new Dictionary<string, CanvasRenderer>();
        private readonly Dictionary<string, Material>       _lineMaterialInstances = new Dictionary<string, Material>();

        // 连线段分组缓存（按子节点类型名）：复用字典与列表，每次重建仅清空列表内容，避免重复 new 造成 GC
        private readonly Dictionary<string, List<(Vector3 from, Vector3 to)>> _segmentsByType
            = new Dictionary<string, List<(Vector3 from, Vector3 to)>>();

        /// <summary>标记连线 Mesh 为脏，将在下一次 LateUpdate 中重建。</summary>
        public void MarkLineDirty() => _lineMeshDirty = true;
        private bool _lineMeshDirty = true;

        /// <summary>
        /// 为配置中每种有效节点类型（需有 line.material）创建对应的 CanvasRenderer，
        /// 克隆材质实例（避免污染原始资产），并清理旧的对象。
        /// CanvasRenderer 是 Unity UI 的底层渲染器，SetMesh()+SetMaterial() 可在 Canvas 中渲染自定义 Mesh。
        /// </summary>
        private void InitLineMeshRenderers()
        {
            // 清理旧的材质实例和连线 GameObject
            foreach (var mat in _lineMaterialInstances.Values)
                if (mat) Destroy(mat);
            _lineMaterialInstances.Clear();

            foreach (var cr in _lineCanvasRenderers.Values)
            {
                if (cr)
                {
                    // 先销毁 CanvasRenderer 持有的合并 Mesh（原生对象不被 GC，否则每次重建泄漏一个/类型），
                    // 再销毁承载它的 GameObject。
                    var mesh = cr.GetMesh();
                    if (mesh) Destroy(mesh);
                    cr.SetMesh(null);
                    Destroy(cr.gameObject);
                }
            }
            _lineCanvasRenderers.Clear();

            if (config.nodeTypes == null) return;

            foreach (var nodeType in config.nodeTypes)
            {
                // 跳过坏条目（null 类型 / 空 typeName）——`?.` 只护 line，不护 nodeType 本身
                if (nodeType == null || string.IsNullOrEmpty(nodeType.typeName)) continue;
                if (!nodeType.line?.material) continue;
                if (_lineCanvasRenderers.ContainsKey(nodeType.typeName)) continue;

                // 连线 GameObject 挂载在 LineContainer 下
                var lineParent = _lineContainer ? _lineContainer : transform;
                var go = new GameObject($"Line_{nodeType.typeName}");
                go.transform.SetParent(lineParent, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale    = Vector3.one;

                // CanvasRenderer：Unity UI 的底层渲染器，在 Canvas 中渲染自定义 Mesh
                var cr = go.AddComponent<CanvasRenderer>();

                var matInstance = Instantiate(nodeType.line.material); // 克隆，避免污染原始资产
                cr.SetMaterial(matInstance, null);

                _lineCanvasRenderers[nodeType.typeName]  = cr;
                _lineMaterialInstances[nodeType.typeName] = matInstance;
            }
        }

        /// <summary>
        /// 重建所有节点类型的连线合并 Mesh。
        /// 顶点坐标使用 NodeDataToLineLocalPos()，与 LineContainer 的局部坐标系一致，
        /// 和节点 RectTransform.anchoredPosition 所对应的局部位置相同。
        /// 最终通过 CanvasRenderer.SetMesh() 提交，在 Canvas 中正确渲染。
        /// </summary>
        private void RebuildAllLineMeshes()
        {
            if (!config) return;

            // 按子节点类型分组收集所有连线段（局部空间坐标）。复用缓存字典与列表：仅清空列表内容、
            // 不重建对象，避免每次重建产生 GC。
            foreach (var kv in _segmentsByType) kv.Value.Clear();

            foreach (var node in config.nodes)
            {
                if (node == null || node.childNodeIds == null) continue;
                foreach (var childId in node.childNodeIds)
                {
                    var child = config.GetNode(childId);
                    if (child == null) continue;

                    // 连线样式归子节点类型（入边样式）：按子节点类型分组、取其 line
                    var childType = config.GetNodeType(child.nodeTypeRef);
                    if (childType == null) continue;

                    var typeName = child.nodeTypeRef;
                    if (!_segmentsByType.TryGetValue(typeName, out var list))
                    {
                        list = new List<(Vector3, Vector3)>();
                        _segmentsByType[typeName] = list;
                    }

                    // 使用局部空间坐标（与节点 anchoredPosition 在同一坐标系）
                    list.Add((NodeDataToLineLocalPos(node), NodeDataToLineLocalPos(child)));
                }
            }

            // 为每种类型重建 Mesh 并交给 CanvasRenderer
            foreach (var kv in _lineCanvasRenderers)
            {
                var typeName = kv.Key;
                var cr       = kv.Value;

                // 销毁旧 Mesh
                var oldMesh = cr.GetMesh();
                if (oldMesh) Destroy(oldMesh);

                if (!_segmentsByType.TryGetValue(typeName, out var segments) || segments.Count == 0)
                {
                    cr.SetMesh(null);
                    continue;
                }

                var nodeType = config.GetNodeType(typeName);
                var lineData = nodeType?.line;
                var newMesh  = BuildCombinedLineMesh(segments, lineData, config.layoutDirection);
                cr.SetMesh(newMesh);
            }
        }

        /// <summary>
        /// 将一批连线段合并为一个 Mesh，委托给共用工具类 <see cref="NodeLineBuilder"/>。
        /// UV.x（0→1）对应线宽方向（边缘渐变），UV.y（弧长/100f）用于流动效果，纹理密度与线长无关。
        /// </summary>
        private static Mesh BuildCombinedLineMesh(
            List<(Vector3 from, Vector3 to)> segments,
            LineTypeData lineData,
            ELayoutDirection dir)
            => NodeLineBuilder.BuildCombinedLineMesh(segments, lineData, dir);
        #endregion
        
        #region 缩放
        [Header("缩放")]
        [Tooltip("是否启用运行时缩放（滚轮 + 滑条）。\n" +
                 "关闭后完全恢复旧行为：不装滚轮输入区（滚轮回到 ScrollRect 的滚动），\n" +
                 "并在 InitTree 时把节点树还原成 1 倍。")]
        [SerializeField] private bool zoomEnabled = true;

        [Tooltip("最小缩放倍率。必须 > 0：滑条走对数映射，要除以 ln(maxZoom / minZoom)。")]
        [SerializeField] private float minZoom = 0.1f;

        [Tooltip("最大缩放倍率。")]
        [SerializeField] private float maxZoom = 3f;

        [Tooltip("默认缩放倍率。resetZoomOnInit 打开时，每次 InitTree 都回到这个值。")]
        [SerializeField] private float defaultZoom = 1f;

        [Tooltip("每格滚轮增减的倍率值（加性）。0.1 = 每格加减 0.1x，走完 0.1x~3.0x 全程约 29 格。\n" +
                 "加性的好处是配置直观：填多少就是每格加减多少（scrollDelta 会先折算成格数，\n" +
                 "不受输入模块单位差异影响）。\n" +
                 "代价是各倍率下的手感不一致 —— 同样一格，在 0.1x 处是翻倍，在 3.0x 处只有 3%。")]
        [SerializeField] private float zoomStepPerScroll = 0.1f;

        [Tooltip("滚轮输入区。留空则自动取 nodeTreeRoot 所属 ScrollRect 的 Viewport，再回落 nodeTreeRoot 的父级。\n" +
                 "⚠ 它必须是「射线能命中的东西」的祖先、且位于 ScrollRect 之下，否则滚轮会被 ScrollRect 抢走，\n" +
                 "原因见 UINodeTreeZoomArea 的类摘要。")]
        [SerializeField] private RectTransform zoomInputArea;

        [Tooltip("缩放滑条（可留空 = 只有滚轮）。取值被强制为归一化的 0~1，与倍率之间走对数映射\n" +
                 "（默认范围下 1.0x 落在 68% 处）。这样换缩放范围时不必再去改每个界面上滑条的 Min / Max。")]
        [SerializeField] private Slider zoomSlider;

        [Tooltip("显示当前倍率的文本（可留空）。")]
        [SerializeField] private TMP_Text zoomValueText;

        [Tooltip("倍率文本的格式串，参数 0 是当前倍率。")]
        [SerializeField] private string zoomValueFormat = "{0:0.0}x";

        [Tooltip("InitTree 时把缩放复位到 defaultZoom。关闭则跨越重建保留当前倍率。")]
        [SerializeField] private bool resetZoomOnInit = true;

        // 当前倍率。真值存在这里而不是每次去读 nodeTreeRoot.localScale：后者可能被外部改写，
        // 而滑条与倍率文本必须和「窗口认为的倍率」保持一致。
        private float _zoom = 1f;

        // nodeTreeRoot 所属的 ScrollRect。可能为 null —— 宿主不一定用 ScrollView 承载节点树。
        private ScrollRect _scrollRect;

        // 运行时实际使用的滚轮输入区，以及那个组件是否由本窗口装上（决定销毁时该不该拆）
        private UINodeTreeZoomArea _zoomArea;
        private bool               _ownsZoomArea;

        // 已接线的滑条。宿主可能在运行时换一根，换掉时要把旧的监听摘干净。
        private Slider _hookedZoomSlider;

        /// <summary>当前缩放倍率。</summary>
        public float Zoom => _zoom;

        /// <summary>缩放倍率变化时触发。滚轮、滑条与代码调用都会触发。</summary>
        public event Action<float> ZoomChanged;

        /// <summary>设置缩放倍率，以<b>视口中心</b>为锚点（该点在屏幕上的位置保持不变）。</summary>
        public void SetZoom(float zoom) => ApplyZoom(zoom, ViewportCenterWorld());

        /// <summary>设置缩放倍率，以指定<b>屏幕点</b>为锚点（该点下方的节点在缩放前后停在原处）。</summary>
        public void SetZoom(float zoom, Vector2 screenPoint)
            => ApplyZoom(zoom, ScreenPointToTreeWorld(screenPoint));

        /// <summary>把缩放复位到 <c>defaultZoom</c>，以视口中心为锚点。</summary>
        public void ResetZoom() => SetZoom(defaultZoom);

        /// <summary>
        /// 滚轮缩放。由 <see cref="UINodeTreeZoomArea"/> 转调，宿主不必自己接线。
        /// 步进是<b>加性</b>的：<c>zoom += zoomStepPerScroll * 格数</c> —— 配置直观，填多少就是每格加减多少。
        /// <para>格数由 <see cref="ScrollUnitsPerNotch"/> 折算而来，<b>不能直接拿 <c>scrollDelta.y</c> 当格数</b>；
        /// 乘的是折算后的格数而非固定加减一次，是为了让触控板那种小数增量也按比例生效。</para>
        /// </summary>
        internal void ZoomByScroll(PointerEventData eventData)
        {
            if (!zoomEnabled || eventData == null) return;

            float delta = eventData.scrollDelta.y;
            if (Mathf.Approximately(delta, 0f)) return;

            float notches = delta / ScrollUnitsPerNotch(eventData);
            ApplyZoom(_zoom + zoomStepPerScroll * notches,
                      ScreenPointToTreeWorld(eventData.position));
        }

        // 上次解析过的输入模块类型与其 scrollDeltaPerTick 属性（反射只在模块类型变化时做一次）
        private Type                                 _scrollModuleType;
        private System.Reflection.PropertyInfo       _scrollPerTickProp;
        private float                                _scrollPerTickFallback = 1f;

        /// <summary>
        /// 一格滚轮对应的 <c>scrollDelta.y</c> 数值。用它把 <c>scrollDelta.y</c> 除成「格数」。
        ///
        /// <para><b>为什么必须折算</b>：这个值随输入模块而异，且<b>没有</b>跨模块的公开常量可问 ——
        /// 旧的 <c>StandaloneInputModule</c> 直接透传 <c>Input.mouseScrollDelta</c>，每格 ±1；
        /// 新输入系统的 <c>InputSystemUIInputModule</c> 每格给的是它的 <c>scrollDeltaPerTick</c>
        /// （默认 <b>6</b>，而且可以在那个组件上改）。不折算的话，把步进配成 0.1 实际会跳 0.6。</para>
        ///
        /// <para>本包不引用 Input System 程序集（宿主可能根本没装），所以按属性名反射去读那个值；
        /// 读不到就按模块类型名回落（1.8 之前的 <c>InputSystemUIInputModule</c> 没有这个属性，
        /// 但比例同样是 6）。反射的开销只在模块类型变化时付一次。</para>
        /// </summary>
        private float ScrollUnitsPerNotch(PointerEventData eventData)
        {
            var module = eventData.currentInputModule;
            if (!module) return 1f;

            var type = module.GetType();
            if (type != _scrollModuleType)
            {
                _scrollModuleType  = type;
                _scrollPerTickProp = type.GetProperty("scrollDeltaPerTick");
                if (_scrollPerTickProp != null && _scrollPerTickProp.PropertyType != typeof(float))
                    _scrollPerTickProp = null;
                _scrollPerTickFallback = type.Name == "InputSystemUIInputModule" ? 6f : 1f;
            }

            // 每次都读属性而不是缓存数值：宿主可以在运行时改 scrollDeltaPerTick
            float units = _scrollPerTickProp != null
                ? (float)_scrollPerTickProp.GetValue(module, null)
                : _scrollPerTickFallback;

            units = Mathf.Abs(units);
            return units < 0.0001f ? 1f : units; // 配成 0 时别把格数除成无穷
        }

        /// <summary>
        /// 装配滚轮输入区：找到 nodeTreeRoot 所属的 ScrollRect，把 <see cref="UINodeTreeZoomArea"/>
        /// 装到它的 Viewport 上（或 Inspector 指定的 <c>zoomInputArea</c> 上）。
        /// <para>为什么必须是 Viewport、而不能是本窗口或 Content，见 <see cref="UINodeTreeZoomArea"/> 的类摘要。</para>
        /// </summary>
        private void EnsureZoomInput()
        {
            _scrollRect = nodeTreeRoot ? nodeTreeRoot.GetComponentInParent<ScrollRect>() : null;

            // 关掉开关也要把已经装上的收回去，否则运行时改这个开关只会改一半
            if (!zoomEnabled) { ReleaseZoomArea(); return; }

            var area = zoomInputArea;
            if (!area && _scrollRect) area = _scrollRect.viewport;
            if (!area && nodeTreeRoot) area = nodeTreeRoot.parent as RectTransform;

            if (!area)
            {
                Debug.LogWarning(
                    "[UINodeTreeWindow] 找不到滚轮输入区：既没有指定 zoomInputArea，nodeTreeRoot 也不在 ScrollRect 里。" +
                    "滚轮缩放不可用，滑条仍可正常使用。", this);
                ReleaseZoomArea();
                return;
            }

            // 换了目标（宿主改了 zoomInputArea / 重建时 Viewport 换了实例）就先把旧的收回去
            if (_zoomArea && _zoomArea.gameObject != area.gameObject) ReleaseZoomArea();

            if (!_zoomArea)
            {
                _zoomArea = area.GetComponent<UINodeTreeZoomArea>();
                // 已经有一个（宿主手工挂的 / 上一次装的）就复用，那种情况下销毁时也不该动它
                _ownsZoomArea = !_zoomArea;
                if (!_zoomArea) _zoomArea = area.gameObject.AddComponent<UINodeTreeZoomArea>();
            }
            _zoomArea.Window = this;

            // 输入区收不到射线 = 滚轮静默失灵，是这套东西最难查的一种坏法，提前喊出来。
            var graphic = area.GetComponent<Graphic>();
            if (!graphic || !graphic.raycastTarget)
                Debug.LogWarning(
                    $"[UINodeTreeWindow] 滚轮输入区 \"{area.name}\" 上没有开启 Raycast Target 的 Graphic，" +
                    "收不到指针事件，滚轮缩放不会生效。给它加一个（哪怕全透明的）Image 并勾上 Raycast Target。", this);
        }

        /// <summary>拆掉滚轮输入区：本窗口装上去的组件销毁，宿主自己挂的只解除回指。</summary>
        private void ReleaseZoomArea()
        {
            if (_zoomArea)
            {
                if (_zoomArea.Window == this) _zoomArea.Window = null;
                if (_ownsZoomArea) Destroy(_zoomArea);
            }
            _zoomArea     = null;
            _ownsZoomArea = false;
        }

        /// <summary>
        /// 接线缩放滑条。滑条一律走<b>归一化</b>取值（0~1），倍率映射由本窗口负责。
        /// </summary>
        private void EnsureZoomSlider()
        {
            if (_hookedZoomSlider && _hookedZoomSlider != zoomSlider)
            {
                _hookedZoomSlider.onValueChanged.RemoveListener(OnZoomSliderChanged);
                _hookedZoomSlider = null;
            }

            if (!zoomSlider) return;

            zoomSlider.wholeNumbers = false;
            zoomSlider.minValue     = 0f;
            zoomSlider.maxValue     = 1f;

            if (_hookedZoomSlider == zoomSlider) return; // InitTree 可能被调多次，别重复订阅
            zoomSlider.onValueChanged.AddListener(OnZoomSliderChanged);
            _hookedZoomSlider = zoomSlider;
        }

        /// <summary>滑条被拖动：按对数映射换算成倍率，以视口中心为锚点缩放。</summary>
        private void OnZoomSliderChanged(float sliderValue)
        {
            if (!zoomEnabled) return;
            ApplyZoom(SliderToZoom(sliderValue), ViewportCenterWorld());
        }

        /// <summary>
        /// InitTree 末尾落一次倍率：开启缩放时复位（或沿用）到目标倍率，关闭时把树还原成 1 倍。
        /// </summary>
        private void ApplyInitialZoom()
        {
            if (!nodeTreeRoot) return;

            if (!zoomEnabled)
            {
                // 关掉缩放就把树还原成 1 倍，别让上一次的缩放状态留在场上
                _zoom = 1f;
                nodeTreeRoot.localScale = Vector3.one;
                RefreshZoomUI();
                return;
            }

            ApplyZoom(resetZoomOnInit ? defaultZoom : _zoom, ViewportCenterWorld(), force: true);
        }

        /// <summary>
        /// 缩放到指定倍率，并平移 nodeTreeRoot，使 <paramref name="focusWorld"/> 这个世界点在屏幕上
        /// 停在原处（滚轮传光标位置，滑条传视口中心）。
        ///
        /// <para><b>为什么缩的是 nodeTreeRoot 的 localScale</b>：它就是 ScrollRect 的 Content，而 ScrollRect
        /// 的边界计算走 <c>content.GetWorldCorners()</c>，localScale 天然被计入 —— 夹取、弹性回弹与惯性
        /// 全部照常工作，不需要另外去改 sizeDelta。<c>anchoredPosition</c> 在<b>父级</b>空间度量，也不受
        /// Content 自身缩放影响，所以补偿量要先换算到父级空间再加。</para>
        ///
        /// <para>连带的既有表现（都是想要的，不必「修」）：连线 Mesh 在 Content 之下，随之缩放、<b>线宽也一起缩</b>；
        /// 信息弹窗的偏移施加在弹窗层空间，<b>不随缩放变小</b>（见 <see cref="PositionInfoPanel"/>）；
        /// <see cref="UIScrollingBackground"/> 只跟 <c>Content.anchoredPosition</c> 的增量走，所以补偿平移会让
        /// 背景跟着平移一下（与手动平移无异），背景本身不缩放。</para>
        /// </summary>
        /// <param name="zoom">目标倍率，会被夹到 [minZoom, maxZoom]。</param>
        /// <param name="focusWorld">缩放锚点（世界坐标）。</param>
        /// <param name="force">true 时即使倍率没变也重写一遍 scale 与 UI（InitTree 重建后用）。</param>
        private void ApplyZoom(float zoom, Vector3 focusWorld, bool force = false)
        {
            if (!nodeTreeRoot) return;

            zoom = Mathf.Clamp(zoom, minZoom, maxZoom);
            if (!force && Mathf.Approximately(zoom, _zoom)) return;

            // 锚点在树内的局部坐标：缩放前后它都该是同一个值，缩放后它世界位置的位移就是要补的平移量。
            Vector3 localBefore = nodeTreeRoot.InverseTransformPoint(focusWorld);

            _zoom = zoom;
            nodeTreeRoot.localScale = new Vector3(zoom, zoom, 1f);

            Vector3 deltaWorld = focusWorld - nodeTreeRoot.TransformPoint(localBefore);
            if (nodeTreeRoot.parent)
            {
                Vector3 deltaLocal = nodeTreeRoot.parent.InverseTransformVector(deltaWorld);
                nodeTreeRoot.anchoredPosition += new Vector2(deltaLocal.x, deltaLocal.y);
            }

            // 不停惯性的话，滚轮缩放时残留的甩动会在随后几帧把刚对齐的视口又带跑。
            if (_scrollRect) _scrollRect.StopMovement();

            RefreshZoomUI();

            // LateUpdate 里的 lossyScale 比较也能抓到这次缩放，显式置脏只是少等一帧。
            _visibilityDirty = true;

            ZoomChanged?.Invoke(_zoom);
        }

        /// <summary>把当前倍率同步到滑条与倍率文本。</summary>
        private void RefreshZoomUI()
        {
            // 必须 SetValueWithoutNotify：直接写 value 会回环 —— 写滑条 → onValueChanged → ApplyZoom → 再写滑条。
            if (zoomSlider) zoomSlider.SetValueWithoutNotify(ZoomToSlider(_zoom));

            if (zoomValueText)
                zoomValueText.text = string.Format(
                    string.IsNullOrEmpty(zoomValueFormat) ? "{0:0.0}x" : zoomValueFormat, _zoom);
        }

        /// <summary>倍率 → 滑条归一化值（对数映射）。</summary>
        private float ZoomToSlider(float zoom)
        {
            float span = Mathf.Log(maxZoom / minZoom);
            if (span <= 0f) return 0f;
            return Mathf.Clamp01(Mathf.Log(zoom / minZoom) / span);
        }

        /// <summary>滑条归一化值 → 倍率（对数映射的逆）。</summary>
        private float SliderToZoom(float sliderValue)
            => minZoom * Mathf.Pow(maxZoom / minZoom, Mathf.Clamp01(sliderValue));

        /// <summary>
        /// 视口矩形：ScrollRect 的 Viewport（没指定则是 ScrollRect 自己，与它内部的 viewRect 同源），
        /// 没有 ScrollRect 时回落 nodeTreeRoot 的父级，再回落它自己。
        /// <para>缩放锚点与聚焦夹取都以它为准，故抽成一处。</para>
        /// </summary>
        private RectTransform ViewportRect()
        {
            if (_scrollRect)
                return _scrollRect.viewport ? _scrollRect.viewport : _scrollRect.transform as RectTransform;

            RectTransform area = nodeTreeRoot ? nodeTreeRoot.parent as RectTransform : null;
            return area ? area : nodeTreeRoot;
        }

        /// <summary>视口中心的世界坐标（缩放锚点）。</summary>
        private Vector3 ViewportCenterWorld()
        {
            var area = ViewportRect();
            return area ? area.TransformPoint(area.rect.center) : Vector3.zero;
        }

        /// <summary>
        /// 屏幕点 → 节点树所在平面上的世界坐标。相机按所属 Canvas 的渲染模式取
        /// （Overlay 传 null），与 <see cref="RefreshVisibility"/> 是同一判据。
        /// </summary>
        private Vector3 ScreenPointToTreeWorld(Vector2 screenPoint)
        {
            if (!nodeTreeRoot) return Vector3.zero;

            Camera cam = (_rootCanvas && _rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
                ? _rootCanvas.worldCamera
                : null;

            return RectTransformUtility.ScreenPointToWorldPointInRectangle(
                       nodeTreeRoot, screenPoint, cam, out var world)
                ? world
                : ViewportCenterWorld();
        }

        /// <summary>
        /// 夹住缩放参数，防止在 Inspector 里填出会让对数映射炸掉的值（minZoom ≤ 0 会除出 NaN）；
        /// 顺带接住「在 Inspector 里手改聚焦节点 ID」这条调试路径。
        /// 一个类只能有一个 OnValidate，别的 region 要用也只能挂在这里。
        /// </summary>
        private void OnValidate()
        {
            minZoom           = Mathf.Max(0.01f, minZoom);
            maxZoom           = Mathf.Max(minZoom * 1.01f, maxZoom);
            defaultZoom       = Mathf.Clamp(defaultZoom, minZoom, maxZoom);
            zoomStepPerScroll = Mathf.Max(0.001f, zoomStepPerScroll);

            SyncFocusFromInspector();
        }
        #endregion
        
        #region 聚焦
        [Header("聚焦")]
        [Tooltip("打开时（InitTree、或本窗口被启用）自动滚动到存档里记着的聚焦节点。\n" +
                 "关掉则只有业务显式调用 FocusNode / ScrollToNode 时才滚。")]
        [SerializeField] private bool focusOnOpen = true;

        [Tooltip("【调试用】当前聚焦的节点 ID。这里是【存档值的镜像】——\n" +
                 "真值存在 NodeTreeSaveDataManager 里，运行时每帧同步过来，看到的一定是真值。\n\n" +
                 "Play 模式下在这里改一个 ID，等同于调用 FocusNode(该 ID)：写进存档并立刻滚过去。\n" +
                 "非 Play 模式下改它不做任何事（那时既没有运行时存档，也没有要滚的树）。")]
        [SerializeField] private string focusedNodeId;

        // 待处理的聚焦请求。请求只在这里排队，真正的滚动统一在 LateUpdate 里做，理由有三：
        //  ① InitTree / OnEnable 时 ScrollRect 的布局尚未重建，当场滚会算在旧尺寸上；
        //  ② OnValidate 里不能写 Transform（Unity 会告警 SendMessage 不能在 OnValidate 中调用）；
        //  ③ 同一帧内的多次请求（Awake→InitTree 与 OnEnable 各来一次）自动并成一次。
        private string _pendingFocusNodeId;
        private bool   _hasPendingFocus;

        // 镜像是否已从存档同步过一次。在此之前 OnValidate 不能把 focusedNodeId 当成一次手改：
        // 场景里序列化着的那个值可能是上次调试留下的，会反过来盖掉宿主刚加载进来的存档。
        private bool _focusMirrorReady;

        // 求内容包围盒时复用的角点缓冲（同 ScrollRect 的 m_Corners，避免每次分配）
        private readonly Vector3[] _focusCorners = new Vector3[4];

        /// <summary>
        /// 当前聚焦的节点 ID。真值存在<b>全局存档</b>（<see cref="NodeTreeSaveDataManager.FocusedNodeId"/>）里、
        /// 随宿主的存档一起持久化；窗口自己不另存一份，多个窗口实例读到的是同一个值。
        ///
        /// <para>赋值<b>只记录、不滚动</b>：业务解锁新节点时随手记下最新解锁的那个即可，
        /// 不必关心此刻窗口开没开、树初始化没有 —— 下次打开窗口会自动滚过去（见 <c>focusOnOpen</c>）。
        /// 要当场滚过去请用 <see cref="FocusNode"/>。</para>
        /// </summary>
        public string FocusedNodeId
        {
            get => NodeTreeSaveDataManager.Instance.FocusedNodeId;
            set
            {
                NodeTreeSaveDataManager.Instance.FocusedNodeId = value;
                focusedNodeId = value; // Inspector 镜像跟着走，不必等到下一帧
            }
        }

        /// <summary>
        /// 聚焦到指定节点：<b>记进存档</b>（<see cref="FocusedNodeId"/>）<b>并滚动过去</b>。
        /// 解锁新节点时调这个就对了 —— 既定下「下次打开回到哪」，又让玩家当场看到新解锁的节点。
        /// </summary>
        /// <param name="nodeId">目标节点 ID。传空则只清掉聚焦记录，不滚动。</param>
        public void FocusNode(string nodeId)
        {
            FocusedNodeId = nodeId;
            ScrollToNode(nodeId);
        }

        /// <summary>
        /// 滚动到指定节点，<b>不</b>改动存档里的聚焦记录（临时看一眼别处时用它）。
        /// 节点被滚到视口正中；那一侧的内容不够时贴边，即 ScrollRect 能到的最接近的位置。
        ///
        /// <para>本方法只<b>排队</b>，真正的滚动发生在本帧的 <c>LateUpdate</c>：
        /// 那时 ScrollRect 的布局已经重建，算出来的边界才是对的。同一帧内多次调用只有最后一次生效。</para>
        ///
        /// <para>目标节点<b>不必</b>已经 Spawn 出来 —— 位置直接取自配置数据，
        /// 被视口裁剪掉（还没实例化）的节点照样能滚过去，这也正是常见情形。</para>
        /// </summary>
        /// <param name="nodeId">目标节点 ID。为空则什么都不做。</param>
        public void ScrollToNode(string nodeId)
        {
            _pendingFocusNodeId = nodeId;
            _hasPendingFocus    = true;
        }

        /// <summary>
        /// 每帧维护聚焦相关状态：同步 Inspector 镜像 + 落地待处理的聚焦请求。
        /// 由 <c>LateUpdate</c> <b>最先</b>调用 —— 滚动会挪动内容，排在视口裁剪与弹窗定位之前，
        /// 那两件事同一帧就能看到新位置。
        /// </summary>
        private void UpdateFocus()
        {
            // 存档值可能被别的系统绕过本窗口直接改（NodeTreeSaveDataManager 是全局单例），
            // 每帧同步一次，Inspector 里看到的才一定是真值。
            focusedNodeId     = NodeTreeSaveDataManager.Instance.FocusedNodeId;
            _focusMirrorReady = true;

            if (!_hasPendingFocus) return;
            _hasPendingFocus    = false;
            string nodeId       = _pendingFocusNodeId;
            _pendingFocusNodeId = null;

            // 没记过聚焦节点（新档 / 宿主还没设过）就保持原样，别平白把视口拽走
            if (!string.IsNullOrEmpty(nodeId)) ScrollNodeIntoView(nodeId);
        }

        /// <summary>
        /// Inspector 里手改了 <c>focusedNodeId</c> 时，把它当成一次 <see cref="FocusNode"/>。
        /// 由 <c>OnValidate</c> 转调 —— 一个类只能有一个 OnValidate，故不在本 region 内另写一个。
        /// <para>只排队、不当场滚：在 OnValidate 中写 Transform 会招来
        /// 「SendMessage cannot be called during OnValidate」告警。</para>
        /// </summary>
        private void SyncFocusFromInspector()
        {
            if (!Application.isPlaying || !_focusMirrorReady) return;

            string saved = NodeTreeSaveDataManager.Instance.FocusedNodeId;
            if (focusedNodeId == saved) return;
            // null 与 "" 在这儿是同一件事（序列化出来的空串 vs 存档里没写过），不算改动
            if (string.IsNullOrEmpty(focusedNodeId) && string.IsNullOrEmpty(saved)) return;

            FocusNode(focusedNodeId);
        }

        /// <summary>
        /// 把节点滚到视口正中；那一侧内容不够时贴边。
        ///
        /// <para>位置取自<b>配置数据</b>而不是节点实例：目标节点常常正被视口裁剪掉（还没 Spawn），
        /// 等它出现再滚就永远等不到。坐标经 <c>_nodeContainer.TransformPoint</c> 换算，
        /// 缩放（<c>nodeTreeRoot.localScale</c>）与 CanvasScaler 都在这条变换链里，天然被算进去。</para>
        /// </summary>
        /// <returns>是否真的滚了（树没建好 / 节点不存在时为 false）。</returns>
        private bool ScrollNodeIntoView(string nodeId)
        {
            if (!config || !nodeTreeRoot || !_nodeContainer) return false; // 树还没建起来：静默跳过

            var node = config.GetNode(nodeId);
            if (node == null)
            {
                Debug.LogWarning($"[UINodeTreeWindow] 聚焦失败：配置里没有 nodeId = \"{nodeId}\" 的节点。" +
                                 "存档里记着的聚焦节点可能已被删除或改名。", this);
                return false;
            }

            // _scrollRect 由 EnsureZoomInput 在 InitTree 里解析；这里兜底再解析一次，
            // 让「InitTree 之前就调 ScrollToNode」的用法也能正确夹取。
            if (!_scrollRect) _scrollRect = nodeTreeRoot.GetComponentInParent<ScrollRect>();

            RectTransform viewport = ViewportRect();
            RectTransform content  = _scrollRect && _scrollRect.content ? _scrollRect.content : nodeTreeRoot;
            if (!viewport || !content) return false;

            // 节点中心 → 视口局部空间
            Vector3 nodeLocal  = new Vector3(node.position.x + _nodePositionOffset.x,
                                             node.position.y + _nodePositionOffset.y, 0f);
            Vector3 nodeInView = viewport.InverseTransformPoint(_nodeContainer.TransformPoint(nodeLocal));

            // 要把内容挪动多少，节点才会落到视口正中（视口局部单位）
            Vector2 delta = (Vector2)viewport.rect.center - (Vector2)nodeInView;
            delta = ClampScrollDelta(delta, viewport, content);
            if (delta == Vector2.zero) return true;

            // anchoredPosition 在【父级】空间度量，位移得先从视口空间换算过去
            Vector3 deltaWorld = viewport.TransformVector(delta.x, delta.y, 0f);
            Vector3 deltaLocal = content.parent
                ? content.parent.InverseTransformVector(deltaWorld)
                : deltaWorld;
            content.anchoredPosition += new Vector2(deltaLocal.x, deltaLocal.y);

            // 不停惯性的话，之前甩出去的速度会在随后几帧把刚对齐的视口又带跑
            if (_scrollRect) _scrollRect.StopMovement();

            // 位置变了就该重算可见性。LateUpdate 里的位置比较也能抓到，显式置脏只是少等一帧。
            _visibilityDirty = true;
            return true;
        }

        /// <summary>
        /// 按 ScrollRect 的边界规则夹取位移，使内容不会被滚出视口 —— 这就是「碰到边界则贴边」。
        ///
        /// <para>与 <c>ScrollRect.InternalCalculateOffset</c> 同构：先让内容边界按期望位移挪一遍，
        /// 再看它越界了多少、把这个修正量加回位移里。于是落点<b>恰好是 ScrollRect 认可的位置</b>，
        /// 不会在同一帧被它纠正掉 —— Demo 的 ScrollRect 是 Elastic，不夹取就会看见一次回弹。</para>
        ///
        /// <para>关掉的轴（<c>horizontal</c> / <c>vertical</c> 没勾）一律不动：ScrollRect 不在那个轴上
        /// 夹取，滚过去就再也回不来了。没有 ScrollRect、或它是 Unrestricted 时不夹取 —— 那时没有谁定义边界。</para>
        /// </summary>
        private Vector2 ClampScrollDelta(Vector2 delta, RectTransform viewport, RectTransform content)
        {
            if (!_scrollRect || _scrollRect.movementType == ScrollRect.MovementType.Unrestricted)
                return delta;

            if (!_scrollRect.horizontal) delta.x = 0f;
            if (!_scrollRect.vertical)   delta.y = 0f;

            Bounds  view = new Bounds(viewport.rect.center, viewport.rect.size);
            Bounds  box  = ContentBoundsInViewport(viewport, content);
            Vector3 min  = box.min + (Vector3)delta;
            Vector3 max  = box.max + (Vector3)delta;

            if (_scrollRect.horizontal)
            {
                // 内容比视口宽时两条不会同时成立；比视口窄时按 ScrollRect 的优先级取左边缘对齐
                float toLeft  = view.min.x - min.x; // < 0：内容左边缘缩进了视口里，得往左补
                float toRight = view.max.x - max.x; // > 0：内容右边缘没顶到视口右沿，得往右补
                if (toLeft < -0.001f)      delta.x += toLeft;
                else if (toRight > 0.001f) delta.x += toRight;
            }

            if (_scrollRect.vertical)
            {
                // 竖直方向 ScrollRect 反过来先看上边缘，这里照抄它的优先级
                float toTop    = view.max.y - max.y;
                float toBottom = view.min.y - min.y;
                if (toTop > 0.001f)          delta.y += toTop;
                else if (toBottom < -0.001f) delta.y += toBottom;
            }

            return delta;
        }

        /// <summary>内容矩形在视口局部空间中的包围盒（含各级 localScale，与 ScrollRect 取边界的算法一致）。</summary>
        private Bounds ContentBoundsInViewport(RectTransform viewport, RectTransform content)
        {
            content.GetWorldCorners(_focusCorners);

            Matrix4x4 toView = viewport.worldToLocalMatrix;
            Vector3   min    = toView.MultiplyPoint3x4(_focusCorners[0]);
            Vector3   max    = min;
            for (int i = 1; i < 4; i++)
            {
                Vector3 p = toView.MultiplyPoint3x4(_focusCorners[i]);
                min = Vector3.Min(p, min);
                max = Vector3.Max(p, max);
            }

            var bounds = new Bounds(min, Vector3.zero);
            bounds.Encapsulate(max);
            return bounds;
        }
        #endregion

        #region 视口裁剪
        [Header("视口裁剪")]
        [Tooltip("UI摄像机：留空则自动从父级 Canvas.worldCamera 获取，仍为空则回落 Camera.main。")]
        [SerializeField] private Camera uiCamera;

        [Tooltip("视口裁剪边缘缓冲（像素）：将裁剪范围向外扩展，避免节点在边缘出现闪烁。")]
        [SerializeField] private float cullPadding = 100f;

        // 滞回额外边距（像素）：已激活节点的 despawn 边界 = cullPadding + 此值，比 spawn 边界更宽，消除边界抖动
        private const float DespawnHysteresis = 80f;

        // 当前激活的节点UI：key = nodeId
        private readonly Dictionary<string, UINodeBase> _activeNodes
            = new Dictionary<string, UINodeBase>();

        // 每次可见性刷新的去重集合（避免重复 nodeId 造成 Spawn/Despawn 抖动）；复用以免每帧分配
        private readonly HashSet<string> _visibilitySeen = new HashSet<string>();

        /// <summary>
        /// 刷新所有节点的可见性。
        /// </summary>
        public void RefreshVisibility()
        {
            if (!config || !nodeTreeRoot || !_nodeContainer) return;
            if (config.nodes == null) return;

            // 按 Canvas 渲染模式选裁剪相机：Overlay 用 null（世界坐标即屏幕像素），
            // Camera/World 模式用 worldCamera 将节点世界坐标投影到屏幕。
            Camera cullCam = (_rootCanvas && _rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
                ? _rootCanvas.worldCamera
                : null;

            // 容器世界缩放（CanvasScaler scaleFactor≠1 或缩放画布时 ≠1），用于把节点半尺寸换算到屏幕像素
            Vector3 lossy = _nodeContainer.lossyScale;

            // 检查所有节点是否在屏幕边界内，只为可见节点分配 UI 实例进行显示。
            _visibilitySeen.Clear();
            foreach (var node in config.nodes)
            {
                // 空节点 / 空 nodeId 跳过（后者会令 _activeNodes.ContainsKey 空键抛异常，破坏整轮裁剪）
                if (node == null || string.IsNullOrEmpty(node.nodeId)) continue;
                // 重复 nodeId：仅处理首个，避免同一 id 的屏外副本把屏内实例反复 Spawn/Despawn 抖动
                if (!_visibilitySeen.Add(node.nodeId)) continue;

                // 节点局部坐标 → 世界坐标（经容器世界矩阵，正确反映缩放/旋转）→ 屏幕像素（按渲染模式）。
                // 不再把局部坐标直接加到容器世界坐标：旧法在 scaleFactor≠1 / Screen Space-Camera 下错位且随距离放大。
                Vector3 local = new Vector3(node.position.x + _nodePositionOffset.x,
                                            node.position.y + _nodePositionOffset.y, 0f);
                Vector3 world = _nodeContainer.TransformPoint(local);
                Vector2 sp    = cullCam ? cullCam.WorldToScreenPoint(world)
                                        : new Vector2(world.x, world.y);

                // 节点半尺寸（随容器缩放）转屏幕像素，做包围盒判定而非仅中心，避免大节点边缘尚在屏内即被误剔。
                var type      = config.GetNodeType(node.nodeTypeRef);
                Vector2 half  = (type != null ? type.resolution : new Vector2(80f, 80f)) * 0.5f;
                float halfWpx = half.x * Mathf.Abs(lossy.x);
                float halfHpx = half.y * Mathf.Abs(lossy.y);

                // 滞回：已激活节点用更宽的 despawn 边距、未激活用更窄的 spawn 边距，消除边界处对象池抖动。
                bool  wasActive = _activeNodes.ContainsKey(node.nodeId);
                float margin    = cullPadding + (wasActive ? DespawnHysteresis : 0f);

                bool visible = sp.x + halfWpx >= -margin
                            && sp.x - halfWpx <= Screen.width  + margin
                            && sp.y + halfHpx >= -margin
                            && sp.y - halfHpx <= Screen.height + margin;

                if (visible && !wasActive)
                    SpawnNode(node);
                else if (!visible && wasActive)
                    DespawnNode(node.nodeId);
            }
        }
        #endregion
    }
}
