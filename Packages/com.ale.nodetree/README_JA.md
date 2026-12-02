# ノードツリーシステム（Node Tree System）

<p align="center">
  🌍
  <a href="./README.md">中文</a> |
  <a href="./README_EN.md">English</a> |
  日本語
</p>

Unity 向けの**ビジュアルなノードツリー / スキルツリー / テックツリー**プラグインです。1 つの `NodeTreeData` アセットに**ノード・ノードタイプ・状態タグ・キャンバスレイアウト**を集約し、**ビジュアルエディタ**（キャンバス上でのドラッグ / ズーム / パン / 接続）と、すぐ使える**ランタイム UI**（タイプ別オブジェクトプール、ビューポートカリング、ホイールズーム、URP 流光ライン）を同梱します。各ノードの状態は**タグ（Tag）**で表現され、セーブマネージャが管理します。解放条件は基盤パッケージ `com.ale.toolkit` の**条件システム（`Ale.Condition`）**で判定します。

- データ駆動：1 つの `NodeTreeData`（ScriptableObject）がツリー全体を保持。エディタは Undo / Redo に完全対応。
- 高性能ランタイム：ノードタイプ別のオブジェクトプール、ビューポートカリングによるオンデマンド Spawn / Despawn、ライン Mesh のバッチ化でドローコール削減。
- 拡張可能な条件：`com.ale.toolkit` の条件システム（`Ale.Condition`）に統合。`ConditionExpression` で条件を記述し、`IConditionEvaluator` を実装してカスタム判定器を追加可能。組み込みで `NodeTree.NodeFinished` / `NodeTree.NodeUnlocked` / `NodeTree.NodeHasTag` の 3 判定器。
- セーブ連携：`NodeTreeSaveDataManager` がノードごとの**タグ状態**を管理し JSON シリアライズに対応。任意のセーブシステムに組み込み可能。
- 基盤統合：ノード名 / 説明のローカライズは基盤パッケージ `com.ale.toolkit` の `AttributeValue`(Text) が担う（プロジェクトが toolkit の `ATK_LOCALIZATION` を有効化すると多言語テキスト、無効時はプレーンテキストにフォールバック。本プラグインにローカライズマクロは不要）。ホバーポップアップのフェードは `com.ale.toolkit` の中央 Tween。オブジェクトプールは `com.ale.toolkit` を利用。

---

## モジュール概要

| モジュール | 役割 | 主な型 |
|-----------|------|--------|
| **設定** | ノードツリー設定アセット | `NodeTreeData` |
| **データ** | ノード / タイプ / 状態タグ / カスタム属性 | `NodeData`、`NodeTypeData`、`LineTypeData`、`NodeTagData`、`NodeTagRule` |
| **条件** | Toolkit 条件システムへの接続 | `INodeTreeStateSource`、`NodeTreeConditionContext`、`NodeTreeTags`、判定器（`NodeFinishedEvaluator` / `NodeUnlockedEvaluator` / `NodeHasTagEvaluator`） |
| **セーブ** | ノードごとのタグ状態 | `NodeTreeSaveDataManager` |
| **ランタイム UI** | ノードツリー表示・ホバーハイライト・情報ポップアップ・ホイールズーム・無限スクロール背景 | `UINodeTreeWindow`、`UINodeTreeZoomArea`、`UINodeBase`、`UINodeInfoPanel`、`UIScrollingBackground`、`NodeLineBuilder` |
| **エディタ** | ビジュアル編集 | `NodeTreeEditorWindow`、`NodeDrawer`、`NodeTreeCanvasState`、`NodeTreeDataEditor` |
| **シェーダー** | 流光ライン | `NodeTree/NodeLineFlow` |

ランタイムアセンブリ `Ale.NodeTree.Runtime`、エディタアセンブリ `Ale.NodeTree.Editor`（名前空間も同名）。

---

## 設定アセット `NodeTreeData`

ツリー全体の唯一のデータソース（`ScriptableObject`）。`Assets > Create > NodeTree System/Config Node Tree` で作成し、新規作成時に組み込みノードタイプ（**普通** / **エンディング**）、組み込み状態タグ（**Unlock**（`autoRefresh=true`） / **Finished**（`autoRefresh=false`））、キャンバス原点の**開始ノード**が自動で投入されます。

| フィールド | 説明 |
|-----------|------|
| `nodes` | `List<NodeData>`、全ノードインスタンス |
| `nodeTypes` | `List<NodeTypeData>`、タイプ定義（外観 + UI プレハブ + ライン様式） |
| `tags` | `List<NodeTagData>`、状態タグの語彙（タグ辞書）。組み込みで `Unlock` / `Finished`、任意に追加可能 |
| `layoutDirection` | `ELayoutDirection`、キャンバス全体のレイアウト方向 |
| `zoom` | 予約フィールド。現在は未使用（エディタのキャンバスズームは `EditorPrefs` で永続化されます） |
| `gridSize` | エディタキャンバスのグリッド最小単位長（キャンバス単位、既定 20）。背景グリッド間隔・ドラッグ吸着・矢印キーの移動量が共用します。読み取りは下限 1 を保証する `GridSize` プロパティ経由。実行時は未使用 |

**主な API**：`GetNode(string nodeId)`、`GetNodeType(string typeName)`（見つからない場合は `null`）。

---

## データモデル

### ノード `NodeData`

`NodeTreeData.nodes` に格納されるノードインスタンス。

| フィールド | 説明 |
|-----------|------|
| `nodeId` | ノードの一意 ID（同一 `NodeTreeData` 内で一意） |
| `nodeTypeRef` | いずれかの `NodeTypeData.typeName` を参照。外観と UI プレハブを決定 |
| `comment` | エディタ用メモ（ランタイムに影響なし） |
| `tagRules` | `List<NodeTagRule>`、タグごとに 1 件。各ルールはこのノードに当該タグを付与するための条件（`ConditionExpression`）と、タグが付いている間に表示する説明（`description`）。`tags` 語彙に追随して自動同期 |
| `uiIcon` | ノードアイコン（`Sprite`） |
| `nodeName` / `nodeDesc` | ノード名 / 説明（`com.ale.toolkit` の `AttributeValue`(Text)：プレーンテキスト + 任意のローカライズ参照。`ResolveText()` はローカライズ優先・プレーンにフォールバック）。`nodeDesc` は**既定の説明**で、ノードに付いているタグに説明が書かれていればそちらを表示します（1.10.0 以降、下記 `ResolveDescText` を参照） |
| `position` | キャンバスのピクセル座標 |
| `attributeValues` | `List<AttributeEntry>`（`com.ale.toolkit`）、カスタム属性値。フィールド schema は所属する `NodeTypeData.attributes` が定義 |
| `childNodeIds` | 子ノード ID リスト（ツリー / グラフ構造を構成） |

**主な API**（`NodeData` は `com.ale.toolkit` の `AttributeOwner` を継承）：

- `T GetAttributeValue<T>(string id, T fallback = default)` / `bool SetAttributeValue<T>(string id, T value)` / `AttributeEntry GetEntry(string id)` —— カスタム属性値を O(1) で読み書き。
- `void RebuildAttributes(NodeTreeData config)` —— 所属ノードタイプの `attributes` schema に合わせて `attributeValues` を調整（既定値の追加 / 削除済みの除去 / 型変化時のリセット）。
- `void RebuildTagRules(NodeTreeData config)` —— `config.tags` 語彙に合わせて `tagRules` を同期（追加されたタグのルールを追加 / 削除されたタグのルールを除去）。
- `NodeTagRule GetTagRule(string tagName)` —— 指定タグの `NodeTagRule`（＝そのタグを付与する条件）を取得。
- `string ResolveDescText(NodeTreeData config, INodeTreeStateSource state)`（1.10.0 以降）—— ノードが今表示すべき説明。付いているタグに応じて選びます（規則は下記「状態タグごとの説明」）。ランタイム UI ではウィンドウ版の `UINodeTreeWindow.ResolveNodeDescText(node)` を使えば、状態ソースを自分で渡す必要はありません。

### ノードタイプ `NodeTypeData` とライン様式 `LineTypeData`

`NodeTypeData` はノードの外観・UI・カスタム属性フィールドを記述：`typeName`、`resolution`（サイズ）、`shape`（`ENodeShape`）、`color`、`icon`、`label`、`uiPrefab`（ゲーム内 UI プレハブ、`UINodeBase` が必要）、`line`（`LineTypeData`）、`attributes`（`List<AttributeDefinition>`、`com.ale.toolkit`。本タイプのノードインスタンス用のカスタム属性フィールド schema）。

- **`ENodeShape`**（エディタキャンバスの形状）：`Circle`、`Square`、`Triangle`、`Diamond`、`HorizontalCapsule`、`Parallelogram`、`Pentagon`、`Hexagon`、`Octagon`、`Star`。
- **`LineTypeData`**：`lineType`（`ELineType`：`Straight` 直線 / `Curve` 曲線 / `Polyline` 折れ線）、`lineWidth`（ピクセル）、`material`（ライン用マテリアル。`NodeTree/NodeLineFlow` と組み合わせると流光表現）、`color`（ライン色）。
- **ライン様式の帰属**：各接続線（矢印を含む）は、その**子（ターゲット）ノードタイプ**の `LineTypeData`（線種 / 線幅 / マテリアル / 色）で描画されます —— すなわち「親からこの（子）タイプのノードへ向かう既定のライン様式」です（従来は**親**ノードタイプで描画していました）。

### 状態タグ `NodeTagData` / タグルール `NodeTagRule`

ノードの状態は**タグ（Tag）**で表現します。`NodeTreeData.tags` がタグの語彙（辞書）を、各 `NodeData.tagRules` がそのノードで各タグを付与する条件を保持します。

- `NodeTagData`：タグ辞書の 1 エントリ —— `tagName`（タグ名）、`description`（説明）、`color`（`Color`、エディタ表示色）、`autoRefresh`（`bool`：条件による自動再計算の対象か）。組み込みで `Unlock`（`autoRefresh=true`）と `Finished`（`autoRefresh=false`）。任意に追加可能。
- `NodeTagRule`：ノード×タグの 1 ルール —— `tagName`（対象タグ名）+ `condition`（`ConditionExpression`：このノードに当該タグを付与するための門）+ `description`（1.10.0 以降。`AttributeValue`(Text)、当該タグが付いている間にこのノードが表示する説明。既定は空）。空の `ConditionExpression` は門なし（常に通過）扱い。`NodeData.tagRules` は `NodeData.RebuildTagRules(config)` で `tags` 語彙に自動同期し、`NodeData.GetTagRule(tagName)` で個別取得。
- ノードのカスタム属性：テンプレート側 `NodeTypeData.attributes`（`List<AttributeDefinition>`、`com.ale.toolkit`）がフィールド schema を定義し、インスタンス側 `NodeData.attributeValues`（`List<AttributeEntry>`）が値を保持。両者は `NodeData.RebuildAttributes` で同期。`NodeData` は `com.ale.toolkit` の `AttributeOwner` を継承し、旧来の条件フィールドは一切持ちません。

#### 状態タグごとの説明（1.10.0 以降）

各ノードは状態タグごとに別の説明（`NodeTagRule.description`）を持てます。そのタグが付いている間はその説明を表示します —— 例えば解放後は「開始できます」、完了後は「クリア済み」。どれを使うかは `NodeData.ResolveDescText` が決めます：

1. タグ語彙 `NodeTreeData.tags` を**後ろから前へ**たどり、「ノードに付いていて、かつこのノードで説明が書かれている」最初のタグが採用されます —— つまり**語彙で後ろにあるタグが優先**です。組み込みの `Unlock` は `Finished` より前にあるので、完了したノードは `Finished` の説明を表示します。優先順を変えたいときは、エディタの「タグ」タブでタグをドラッグして並べ替えてください。
2. 空白だけの説明は未記入とみなし、次のタグへ進みます。
3. どれも当てはまらなければ、ノードの `nodeDesc` を使います。

ノード上の説明テキスト（`UINodeBase.nodeDescText`）、情報ポップアップ（`UINodeInfoPanel.nodeDescText`）、「説明が空ならポップアップしない」の判定はすべてこの規則に従います。したがって**あるタグにだけ説明を書き、`nodeDesc` を空にしておけば**、そのタグが付くまでノードには説明がなく、ホバーしてもポップアップは出ません —— ストーリー回想で「未読ノードのネタバレを防ぐ」ならこの設定だけで済み、コードは不要です。どのタグにも説明を書いていないノードの挙動は 1.10.0 以前とまったく同じで、既存アセットの移行も不要です。

---

## 条件システム：Toolkit `Ale.Condition` への接続

「ノードにあるタグを付与してよいか」の判定は、独自実装ではなく基盤パッケージ `com.ale.toolkit` の**条件システム（`Ale.Condition`）**が担います。node-tree のランタイムは `Ale.Condition.Core` / `Ale.Condition.Runtime` に、エディタは `Ale.Condition.Editor` に依存します。

- **`ConditionExpression`**：条件を表す構造（2 段の AND/OR：式 → グループ → 項 → パラメータ）。各 `NodeTagRule.condition` がこの型です。空の式は門なし（常に通過）。
- **拡張方式**：`Ale.Condition.IConditionEvaluator` を実装し `[ConditionEvaluator("Key")]` 特性を付けると自動発見・登録されます。判定器は `ctx.GetService<T>()` でデータソースを読みます。

### node-tree 組み込み判定器

いずれも名前空間 `Ale.NodeTree.Runtime`、`IConditionEvaluator` を実装し、ランタイムで自動登録・エディタのドロップダウンで選択可能：

- **`NodeFinishedEvaluator`**：キー `NodeTree.NodeFinished`、パラメータ `target`（対象ノード ID）→ 対象ノードに `Finished` タグが付いているか。
- **`NodeUnlockedEvaluator`**：キー `NodeTree.NodeUnlocked`、パラメータ `target` → `Unlock` タグが付いているか。
- **`NodeHasTagEvaluator`**：キー `NodeTree.NodeHasTag`、パラメータ `target` + `tag` → 指定タグが付いているか。

これら判定器はデータソースインタフェース **`INodeTreeStateSource { bool HasTag(string nodeId, string tag); }`**（セーブマネージャが実装）を通じて状態を照会します。コンテキストは **`NodeTreeConditionContext : IConditionContext`**、タグ名の定数は **`NodeTreeTags.Unlock` / `NodeTreeTags.Finished`**。

### 本パッケージ外のデータを参照する（1.5.1 以降）

解放条件は他システムへの問い合わせを伴うことが多くあります（分岐でどの選択肢を選んだか、特定のアイテムを持っているか、何日目か）。データソースを取得できない判定器は fail-closed で `false` を返すため、**条件が永久に成立せず、しかも何の手掛かりも出ません**。ホスト側の `IConditionContext` を `NodeTreeSaveDataManager.ExternalServices` に渡してください。本パッケージは `INodeTreeStateSource` のみ自前で返し、それ以外の型はすべてそちらへ委譲します。

```csharp
var context = new ConditionContext();                        // Ale.Condition（toolkit 提供）
context.RegisterService<IMyChoiceSource>(myChoiceSource);     // 必ずインタフェースで登録
NodeTreeSaveDataManager.Instance.ExternalServices = context;  // 既定は null＝従来どおりの挙動
```

> ⚠️ **再生のたびに再注入が必要です。** `NodeTreeSaveDataManager` は静的シングルトンで、`SubsystemRegistration` のタイミングで自身を null に戻します（Domain Reload 無効時に前回の状態が残らないようにするため）。注入したコンテキストもそこで失われるので、シーン上のオブジェクトの `Awake`（このリセットより後に走ります）で注入してください。

**カスタム判定器**（例：独自データソースを参照する条件）：

```csharp
[ConditionEvaluator("NodeTree.MyCondition")]
public sealed class MyEvaluator : IConditionEvaluator
{
    public string Key => "NodeTree.MyCondition";
    public string DisplayName => "私の条件";
    public string Category => "NodeTree";
    public IReadOnlyList<ConditionParamDef> ParamSchema => _schema; // パラメータ schema を宣言
    // ctx.GetService<INodeTreeStateSource>() や独自データソースから状態を読む
    public bool Evaluate(IReadOnlyList<ConditionParam> parameters, IConditionContext ctx) { /* ... */ return true; }
}
```

---

## セーブ `NodeTreeSaveDataManager`

各ノードの**タグ状態**を管理する静的シングルトン。`INodeTreeStateSource` を実装し、タグ制で動作します。**MonoBehaviour を継承せず、自動保存も行いません** —— 実際の永続化（ディスクへの読み書き）は宿主のゲームセーブシステムに委ねられ、プラグインはランタイム状態とそのシリアライズのみを担当します。

- **汎用タグ**：`bool HasTag(string nodeId, string tag)`、`void AddTag(string nodeId, string tag)`、`void RemoveTag(string nodeId, string tag)`、`IReadOnlyCollection<string> GetTags(string nodeId)`、`void ClearNode(string nodeId)`。
- **一括入出力 / シリアライズ**：`NodeTreeSaveData Get()`、`void Set(NodeTreeSaveData)`、`string Save()`（JSON を返す）、`void Load(string json)`、`void Reset()`（全記録をクリア、「ニューゲーム」用）。実際の落とし込みは宿主に委ねます。データ構造 `NodeTreeSaveData { List<NodeTagState> nodes; string focusedNodeId }`、`NodeTagState { string nodeId; List<string> tags; }`。
- **フォーカスノード**（1.8.0 以降）：`string FocusedNodeId { get; set; }` —— UI を開いたときに自動でスクロールする先です。通常は直近にアンロックしたノードを書き込みます。`Get` / `Set` / `Save` / `Load` / `Reset` でセーブと一緒に往復し、タグ状態と同様に**グローバルに 1 つだけ**（ノードツリーアセットごとではありません）。このキーを持たない旧セーブは空文字列として読まれ、「まだフォーカスなし」を意味します。UI 側の入口は [`UINodeTreeWindow`](#uinodetreewindow) を参照してください。
- **便利ファサード**（内部で条件を自己判定し、設定できたかを返す）：`bool TrySetTag(NodeTreeData config, string nodeId, string tag)`、`bool TrySetUnlock(NodeTreeData config, string nodeId)`、`bool TrySetFinished(NodeTreeData config, string nodeId)`。
- **一括再計算**：`void RefreshAllNodeStates(NodeTreeData config)` —— `autoRefresh` タグを条件で再計算して付与（達成で付与・単調で外さない・不動点反復で連鎖解放に対応）。**注意**：`autoRefresh` タグの**空条件は通過扱い（fail-open）**です。開始 / ルートノードがこれにより自動で解放されるのは想定どおりですが、非ルートノードは `Unlock` 条件を**明示的に設定**しないと、自動でタグが付与されてしまいます。

```csharp
var save = NodeTreeSaveDataManager.Instance;

// 業務タイミングで能動的に状態を設定：内部で当該タグの条件を自己判定し、設定できたかを返す
save.TrySetFinished(config, "chapter_01");   // 本章を読了→完了を付与（Finished の条件は通常空＝直接通過）

// パネルを開いた / セーブをロードした後、全 auto タグを再計算（Unlock は前提の完了状況で連鎖解放）
save.RefreshAllNodeStates(config);
bool unlocked = save.HasTag("chapter_02", NodeTreeTags.Unlock);

// セーブの往復（落とし込みは宿主）
string json = save.Save();
save.Load(json);
```

---

## ランタイム UI

### `UINodeTreeWindow`

ランタイムのノードツリー UI ウィンドウ（単体の `MonoBehaviour`）。UI ルートにアタッチし、`config`（`NodeTreeData`）とコンテンツルートコンテナを指定すればツリー全体を表示します。

- 各ノードの位置 / サイズから**ルートコンテナの Size を自動計算・設定**；
- **ノードタイプ別にオブジェクトプール**（`com.ale.toolkit` の `ToolkitGameObjectPool`）を維持し、**ビューポートカリングでオンデマンドに Spawn / Despawn**；
- **ノードタイプごとにライン Mesh を統合生成**（ドローコール削減）。UV は `NodeTree/NodeLineFlow` と連携して流光表現；
- `LateUpdate` でダーティフラグに応じてラインを再構築。
- **情報ポップアップの一元管理**（1.6.0 以降）：`infoPanelPrefab` にポップアップのプレハブを指定すると、ウィンドウが自身の配下に `InfoPanelLayer`（ScrollView の外・最後の兄弟）とオブジェクトプールを自動生成し、ホバー時に**ノード中心 ＋ `infoPanelOffset`**（既定 `(0, 120)`。ノードの上）へ配置してスクロール / ズームに追従させます。詳細は [`UINodeInfoPanel`](#uinodeinfopanel)。
- **ランタイムズーム**（1.7.0 以降）：ホイールは**カーソル位置を基点**に、スライダーはビューポート中心を基点にズームします。スケールするのは `nodeTreeRoot` の `localScale` です。範囲は `minZoom`~`maxZoom`（既定 `0.1`~`3`）、既定倍率は `defaultZoom`（`1`）、ホイール 1 ノッチごとに `zoomStepPerScroll`（`0.1`。全域でおよそ 29 ノッチ）を加減します。`zoomSlider` を割り当てればドラッグでズームでき（ウィンドウ側で正規化 `0~1` に強制し、倍率とは**対数マッピング**。既定範囲では 1.0x が 68% の位置）、`zoomValueText` を割り当てれば `zoomValueFormat`（`"{0:0.0}x"`）で現在倍率を表示します。ホイールの入力領域はウィンドウが自動で用意します。詳細は [`UINodeTreeZoomArea`](#uinodetreezoomarea)。
- **フォーカスジャンプ**（1.8.0 以降）：`FocusNode(nodeId)` が対象ノードを**ビューポートの中央**へスクロールさせます。その側のコンテンツが足りない場合は端に寄せます（ScrollRect が到達できる最も近い位置）。どのノードにフォーカスしているかはグローバルセーブ（`NodeTreeSaveDataManager.FocusedNodeId`）に記録され、`focusOnOpen`（既定でオン）により `InitTree` 時とウィンドウ有効化時に自動でそこへ戻ります。記録がなければその場に留まります。位置は実体ではなく**設定データ**から取得するため、**対象ノードが Spawn 済みである必要はありません** —— ビューポートカリングで消えているノードにもスクロールでき、むしろそれが通常のケースです。ズームも計算に含まれます。Inspector の `focusedNodeId` はセーブ値の**ミラー**で（毎フレーム同期するので常に真値）、Play モード中にそこへ ID を入力すると `FocusNode` を呼ぶのと同じです。デバッグに便利です。
- `refreshStatesOnInit`：オンにすると `InitTree` 時に `NodeTreeSaveDataManager.RefreshAllNodeStates(config)` を自動実行し、全 `autoRefresh` タグを再計算。
- `forceUnlockForTest` ＋ `forceUnlockTags`（デバッグ用。1.5.2 以降。旧名 `unlockAllForTest`）：スイッチをオンにすると `InitTree` 時に `forceUnlockTags` のタグを全ノードへ付与し、解放条件とセーブ状態を無視してツリー全体を確認できます。**リストが空の場合はタグ辞書（`NodeTreeData.tags`）のすべてのタグ**を付与します —— 設定ゼロで機能し、ホストがタグ名を変えてもスイッチが静かに無効化されません（「進入可否」を決めるのはホスト側であり、独自タグで判定しているホストに `Unlock` だけ付けても効果がないためです）。絞りたい場合のみリストに列挙してください。付与はメモリ上の状態のみで、セーブファイルは書き換えません。リリース前はオフに。

**主な API**：`InitTree(NodeTreeData configOverride = null)`（ツリー全体を初期化 / 再構築）、`RefreshAllNodeStates()`（`NodeTreeSaveDataManager` 経由で全 auto タグを再計算）、`SelectNode(string nodeId)`、`RefreshVisibility()`（ビューポートカリングを再計算）、`MarkLineDirty()`（ラインを再構築対象としてマーク）、`ShowNodeInfoPanel(string nodeId)` / `HideNodeInfoPanel(string nodeId)` / `HideAllNodeInfoPanels(bool instant = false)`（情報ポップアップ。ホバー時は自動的に呼ばれますが、「複数ノードのポップアップを固定表示する」用途で直接呼ぶこともできます）、`ResolveNodeDescText(NodeData node)`（ノードが今表示すべき説明。付いている状態タグに応じて選び、ノードのテキスト・情報ポップアップ・「説明が空ならポップアップしない」の判定で共用）（1.10.0 以降）、`Zoom`（現在倍率）/ `SetZoom(float)`（ビューポート中心が基点）/ `SetZoom(float, Vector2)`（指定スクリーン座標が基点）/ `ResetZoom()` とイベント `ZoomChanged`（1.7.0 以降）、`FocusNode(string nodeId)`（セーブに記録してスクロール）/ `ScrollToNode(string nodeId)`（スクロールのみ）/ `FocusedNodeId`（記録のみ。グローバルセーブを読み書き）（1.8.0 以降）。

### `UINodeTreeZoomArea`

ホイールズームの入力領域（`MonoBehaviour` + `IScrollHandler`）。唯一の役割は**正しい階層でホイールを受け取り**、そのまま `UINodeTreeWindow` へ渡すことです（オン / オフもステップ幅もウィンドウ側にあります）。ウィンドウが `InitTree` 時に `ScrollRect.viewport` へ**自動でアタッチ**します（`[AddComponentMenu("")]` を付けてあるため Add Component メニューには出ません）。**ホスト側で手動アタッチする必要はありません**。別の場所でホイールを受けたい場合はウィンドウの `zoomInputArea` を指定してください。

**なぜ `IScrollHandler` をウィンドウ自身に実装しないのか**：`ScrollRect` も同じインターフェースを実装しており、uGUI のディスパッチは `ExecuteEvents.GetEventHandler<IScrollHandler>(レイキャスト対象)` —— 命中したオブジェクトから**上へ**辿って最初の実装者で止まります。ウィンドウは通常、画面全体のルートに付いていて ScrollView の**祖先**なので、必ず `ScrollRect` に負けます。`Content` に付けても駄目です —— カーソルが空白部分にあるときレイキャストが当たるのは `Viewport` の Image であり、`Content` は上へ辿る経路上に存在しません。両方の経路で先に来るのは `Viewport` だけです：ノード上なら「ノード → Content → **Viewport** → ScrollView」、空白上なら「**Viewport** → ScrollView」。

⚠ 入力領域には `Raycast Target` が有効な `Graphic` が必要です（標準 ScrollView テンプレートの `Viewport` は `Image` を持つため既定で満たされます）。無い場合はウィンドウが警告を出します —— レイキャストが届かない状態はホイールが黙って効かなくなるという、このあたりで最も原因を追いにくい壊れ方だからです。

`Input.mouseScrollDelta` を直接読まず `IScrollHandler` を通すのは、入力バックエンドに依存しないためです —— 新旧どちらのインプットシステムもホイールをここへ届けます。⚠ ただし**値そのものは正規化されません**：`StandaloneInputModule` は 1 ノッチ ±1、新インプットシステムの `InputSystemUIInputModule` は自身の `scrollDeltaPerTick`（既定 6）を返します。ウィンドウ側で `scrollDelta` を**ノッチ数**へ換算してから `zoomStepPerScroll` を掛けるため（1.7.2 以降）、設定した値がそのまま 1 ノッチあたりの増減になります。

### `UINodeBase`

ノード UI 基底クラス（`MonoBehaviour` + `IPoolable` + ポインタイベント）。ノード UI プレハブにアタッチし、`UINodeTreeWindow` がプール経由で生成・バインドします。機能：ノードアイコン表示、名前 / 説明テキスト（`AttributeValue.ResolveText()` で解決し `TMP_Text` に反映。説明はノードに付いている状態タグに応じて選び、バインド時に 1 回取得）、**ホバーハイライト**（`com.ale.toolkit` の中央 Tween ベース）、ホバー時に所属ウィンドウへ**情報ポップアップ**を要求、クリックコールバック。

> 1.6.0 以降、情報ポップアップは**ノードが持たなくなり**、`UINodeTreeWindow` が一元管理します。[`UINodeInfoPanel`](#uinodeinfopanel) を参照。

**オーバーライド可能な仮想メソッド / イベント**：

- `OnBindData(NodeData data, NodeTypeData type)` / `OnUnbindData()` —— データのバインド / アンバインド（`OnDespawn` で自動アンバインド）。
- `OnNodeSelected()` / `OnNodeDeselected()` —— 選択 / 選択解除の視覚フィードバック。
- `OnPointerEnterNode()` / `OnPointerExitNode()` —— ホバー：ウィンドウへ情報ポップアップの表示 / 非表示を要求し、あわせてハイライト状態へ出入り。
- `ShowInfoPanel()` / `HideInfoPanel()`（`protected virtual`）＋ シリアライズスイッチ `showInfoPanelOnHover` ＋ `OwnerWindow` —— **情報ポップアップ**。基底実装は `OwnerWindow.ShowNodeInfoPanel(nodeData.nodeId)` / `HideNodeInfoPanel(...)` への委譲です。条件を足したい場合（未解放ノードは出さない等）はオーバーライドしてください（状態に応じて説明を差し替えたり隠したりしたいだけなら、1.10.0 以降のタグごとの説明で足り、オーバーライドは不要です）。`HideInfoPanel` は意図的にスイッチを**見ません** —— 既に出ているポップアップの途中でスイッチを切った場合も、それは閉じられる必要があるためです。`OwnerWindow` は Spawn 時にウィンドウが注入します（`GetComponentInParent` は使いません —— `nodeTreeRoot` はウィンドウコンポーネントの外に置けるため、親を辿っても見つかる保証がないからです）。
- `SetHighlight(bool on, bool instant = false)`（非仮想・唯一の書き込み入口）+ `OnHighlightBegin(bool instant)` / `OnHighlightEnd(bool instant)`（`protected virtual` フック）+ `IsHighlighted` —— **ホバーハイライト**。基底実装は `highlightImage` の alpha を `0` と `highlightAlpha` の間でフェードします。**状態は `SetHighlight` が持ち、見た目はフック側**なので、サブクラスはフックだけをオーバーライドすれば済みます。`SetHighlight` は外部からも呼べます（「あるパス上の全ノードをハイライト」など）。
- `OnNodeClicked(PointerEventData)` + `event Action<UINodeBase> Clicked` —— クリックコールバック（イベント購読、またはサブクラスでオーバーライドして SE / ダイアログ / ストーリーなどを発火）。
- `OnSpawn()` / `OnDespawn()` —— `IPoolable` プールコールバック（`OnDespawn` → 自動 `OnUnbindData`。再利用時に古い状態が残らない）。
- `OnDisable()`（`protected virtual`）—— 非アクティブ化時にポップアップを閉じ、ハイライトを復帰。サブクラスでオーバーライドする場合は必ず `base.OnDisable()` を呼んでください。

**ハイライト層のプレハブ設定**：`highlightImage` はノード土台の上、アイコン・テキストの下に置き、stretch で全面に広げ、初期 `alpha = 0`、そして **Raycast Target をオフ**にしてください —— alpha が 0 の `Image` でもレイキャストは遮ります（`Image.IsRaycastLocationValid` は既定で `color.a` を見ません）。ハイライト層が外側にはみ出すと隣接ノードのホバーとクリックを奪ってしまいます。デモの 2 つのノードプレハブは各自の土台と同じ sprite を流用しているため、ハイライトの形状が自然にノードと一致します。

**サブクラス実装時の注意**：

- **`instant` を必ず尊重すること**：`true` のときは即座に反映し、進行中の Tween を残してはいけません —— このパスはオブジェクトプールへの返却時と非アクティブ化時の復帰に使われ、toolkit の Tween は **GameObject の非アクティブ化では停止しません**。残った Tween は次の再利用に染み出します（「無関係なノードがなぜか光っている」という症状）。
- Tween の既定は `unscaled = true`（`Time.timeScale = 0` でも進行）。ノードツリーのパネルは通常ポーズ画面から開くため、`false` に変えないでください。
- 典型的な使い方 —— 未解放ノードはハイライトしない：

```csharp
protected override void OnHighlightBegin(bool instant)
{
    if (nodeData == null) return;
    if (!NodeTreeSaveDataManager.HasTag(nodeData.nodeId, NodeTreeTags.Unlock)) return;
    base.OnHighlightBegin(instant);   // 解放済みのみ基底のフェードを実行
}
```

### `UINodeInfoPanel`

情報ポップアップのコンポーネント（`MonoBehaviour` + `IPoolable`、1.6.0 以降）。**独立したポップアップ用プレハブ**にアタッチし、`UINodeTreeWindow.infoPanelPrefab` に設定すると、ウィンドウがオブジェクトプール経由で取得・配置・回収まで一元管理します —— ノード側はポップアップを持ちません。

| フィールド | 既定値 | 説明 |
|------------|--------|------|
| `canvasGroup` | — | フェードを制御する `CanvasGroup`。空の場合は同じ GameObject から自動取得。 |
| `fadeInDuration` / `fadeOutDuration` | 0.2 / 0.3 | フェードイン / アウトの長さ（秒）。 |
| `nodeNameText` / `nodeDescText` / `iconImage` | — | **任意**の接続先：バインド時にそれぞれ `NodeData.nodeName.ResolveText()` / `UINodeTreeWindow.ResolveNodeDescText(node)`（状態タグごとの説明、1.10.0 以降）/ `uiIcon` で埋めます。未接続ならスキップ（デモのポップアップ文言は Unity Localization 側で駆動するため、3 つとも未接続）。 |

**主な API**：`Bind(NodeData, NodeTypeData)` / `Unbind()`（`virtual`。オーバーライド時は必ず `base` を呼ぶこと）、`Show(bool instant = false)` / `Hide(bool instant = false)`（**非仮想**）、読み取り専用の `BoundNode` / `BoundType` / `Rect` / `IsVisible` / `IsRecyclable` / `OwnerWindow`（所属ウィンドウ。プールから取り出す際にウィンドウが注入、1.10.0 以降）。

**オーバーライド可能なフック**：`OnShowBegin(bool instant)` / `OnHideBegin(bool instant)`（`protected virtual`）—— 基底実装は `canvasGroup` の alpha を 1 / 0 へ補間します。スケールイン、スライドなど独自の出現表現に差し替え可能です。`instant` に関する注意は `UINodeBase` のハイライトフックと同じです。

`Show` / `Hide` を意図的に `virtual` に**していない**理由：`IsVisible` はウィンドウがポップアップを回収する唯一の判断材料であり、サブクラスが `base` を呼び忘れるとポップアップが永久に回収されません（プールのリーク）。状態は非仮想の入口が持ち、見た目はフック側に置いています。

**ポップアップ用プレハブの設定**：

- ルート `RectTransform` の anchor は **(0.5, 0.5)**（**非ストレッチ**であれば可。レイヤー側の中央 `pivot` と組み合わせることで、ウィンドウは `localPosition` を書くだけで配置できます）。
- **Pivot は「計算された点にポップアップのどの部分を合わせるか」を決めます。ノードに面した辺に置いてください** —— ノードの上に出すなら**下辺中央 `(0.5, 0)`**、下なら `(0.5, 1)`、右なら `(0, 0.5)`。

  ウィンドウが書き込むのは `localPosition` であり、RectTransform の `localPosition` が位置決めするのは**ピボット**です。つまり「ノード中心 ＋ `infoPanelOffset` × ズーム」の点にピボットが来ます。

  既定の中央 `(0.5, 0.5)` が不適な理由：ポップアップの**サイズはズームに追従しません**（次の項目）。中央ピボットだとアンカーからノード側へ**固定長**の半分の高さがはみ出しますが、アンカーとノードの距離はズームに応じて縮みます。低倍率ではその半分の高さが必ずノードを覆います。辺ピボットにすれば `infoPanelOffset.y` は「ノード中心からポップアップの**下辺**までの距離」を意味し、ノードの半分の高さと同じ比率でズームに追従するため、「ノードを覆うかどうか」の結論はどの倍率でも変わりません。

  > デモの `UINodeInfoPanel.prefab` は現在も `(0.5, 0.5)` のままです。Pivot を変えると 1 倍時にポップアップが高さの半分だけ上へ移動し、`infoPanelOffset` の再調整が必要になるため、判断は利用者に委ねています。
- **`blocksRaycasts` はオンにしないでください**（`Awake` で強制的にオフにします）。ポップアップとノードは別のサブツリーにあるため、カーソルを覆った瞬間に `PointerExit` → 非表示 → カーソルがノードへ戻る → `PointerEnter` → 表示、という目に見えるちらつきのループになります。
- レイヤーはウィンドウ自身の `RectTransform` 配下（最後の兄弟）に自動生成されます。**ScrollView の `Viewport` の外**である必要があります —— さもないと `Mask` に切られ、さらに「他のノードに隠れる」問題に逆戻りします。別の場所に置きたい場合は `infoPanelLayer` で指定してください。
- **オフセットはウィンドウ側に配置**：ポップアップの位置は ノード中心 ＋ `UINodeTreeWindow.infoPanelOffset`（既定 `(0, 120)`。ノードの上）です。`NodeData.position` はそもそもノードの中心なので、サイズに応じた補正は不要です。
- **オフセットはズームに比例します**（1.7.3 以降）：`infoPanelOffset` は**ズーム 100% のときの値**です。オフセットはノードコンテナ空間で加算してからレイヤー空間へ換算しており、コンテナの `localScale` こそが現在の倍率なので、縮小するとポップアップも小さくなったノードへ寄っていき、遠くに取り残されません。
- ポップアップ**自身のサイズ**はズームに追従しません：ポップアップはズームの連鎖の外にあるレイヤー上に置かれているためです。これは意図的な仕様です —— ポップアップは読ませるものであり、読めなくなるまで縮むべきではないからです。

**説明が空ならポップアップしない**：ウィンドウはプールからインスタンスを取得する**前**にノードの現在の説明を解決し（`ResolveNodeDescText`：状態タグごとの説明、どれもなければ `nodeDesc`）、空または空白のみの場合は何も表示せず、インスタンスも生成しません —— 中身のない枠は情報を与えず、下のノードを隠すだけだからです。あるタグにだけ説明を書き `nodeDesc` を空にすれば、「そのタグが付くまでポップアップしない」になります（1.10.0 以降）。⚠ 判定は**説明のみ**を見ます：ポップアップの文言がそれ以外（デモのように `LocalizeStringEvent` の固定テキスト）から来る場合でも、ノードの説明を入力しないと表示されません。

**複数同時表示**：ポップアップは `nodeId` で索引されるため、複数ノードに対して同時に `ShowNodeInfoPanel` できます。`Hide` はフェードアウトを開始するだけでプールへは戻さず、ウィンドウが `LateUpdate` で `IsRecyclable` をポーリングして回収します —— したがってフェードアウト中に再びホバーしても同じインスタンスを再利用してフェードインし直すため、ちらつきません。

### `UIScrollingBackground`

四方連続の無限スクロール背景コンポーネント（`RawImage` uvRect UV スクロール）。背景オブジェクトにアタッチすると、`RawImage` の**初期 Rect サイズ**を 1 タイルとしてビューポートを敷き詰め（`uvRect.size = ビューポート / タイル`）、スクロール時は `uvRect` のオフセットだけを変更——テクスチャの **Repeat** サンプリングにより四方連続の無限タイリングを実現します。1 オブジェクト・1 ドローコール・タイルインスタンスゼロ・毎フレームアロケーションゼロ（静止時はコストゼロ）。

| フィールド | 説明 |
|-----------|------|
| `scrollRect` | 追従する `ScrollRect`（任意）。バインドすると `LateUpdate` で `Content.anchoredPosition` の増分をポーリングし、Content と**同方向**にスクロール（ドラッグ / 慣性 / 弾性 / コード駆動を一律にカバー。初回フレームと再バインドはスナップショットのみで差分を再生しないためジャンプなし）。null の場合は公開 API での手動駆動のみ。 |
| `image` | タイリング表示用の `RawImage`。null の場合は自身と子オブジェクト（非アクティブ含む）から自動検索。その**初期 Rect サイズがタイルサイズ**（≤0 の場合はテクスチャのピクセルサイズにフォールバック）。 |
| `viewportMode` | ビューポートサイズの取得元：`SelfRect` = 本コンポーネントの RectTransform（image が子の場合は自動ストレッチ）；`Screen` = 画面サイズ（ルート `Canvas.scaleFactor` でキャンバス単位へ換算し、解像度変化をポーリングして自動再適合）。 |
| `speedMultiplier` | X / Y 軸別のスクロール速度倍率（`Vector2`）：1 = Content と同速；<1 遠景パララックス；>1 近景パララックス；0 = その軸は静止；負値 = その軸は逆方向。ScrollRect 追従パスにのみ適用。 |

**主要 API**：`ScrollBy(Vector2)`（手動の視覚増分、倍率は乗算しない）、`SetScrollOffset(Vector2)` / `ResetOffset()`、`SetScrollRect(ScrollRect)`（ランタイム再バインド、ジャンプなし）、`Refit()`（レイアウト変更後の再適合）；プロパティ `SpeedMultiplier`（`Vector2` 軸別）、`ViewportMode`、`TileSize`（読み取り専用）、`ScrollOffset`（読み取り専用）。

> ⚠ テクスチャのインポート設定 **Wrap Mode は必ず Repeat**（そうでないとタイル境界で引き伸ばし / クランプが発生。コンポーネントが Awake で警告します）。`RawImage` が `Texture2D` を直接参照するため、アトラス内 Sprite は非対応。デモプレハブの `ImgBackground` が想定どおりの構成例です（Scroll View にバインド、`Screen` ビューポート、倍率 1）。

### `NodeLineBuilder`

静的なライン Mesh 構築ユーティリティ（ランタイム利用可）：`BuildCombinedLineMesh(segments, LineTypeData, ELayoutDirection)` は親→子のセグメント群をライン種別（直線 / ベジェ曲線 / 折れ線）ごとに**単一 Mesh へ統合**（ドローコール削減）し、ベジェ幾何ヘルパーも内蔵。UV 規約：`UV.x` はライン幅の両側（エッジフェード）、`UV.y` は累積弧長 / 100（テクスチャ密度はライン長に依存しない）。

---

## ビジュアルエディタ

`Tools > NodeTree > Node Tree Editor`（または `NodeTreeData` アセットの Inspector の「Node Tree Editor で編集」ボタン）で開きます。

- **`NodeTreeEditorWindow`**（`EditorWindow`、IMGUI + GL）：3 カラムレイアウト —— 左：**ノードタイプ / タグ管理**（左側の切替タブは「ノードタイプ / タグ」。旧「条件タイプ」タブは削除済み）、中央：**キャンバス**（ノードのドラッグ / ズーム / パン / 接続）、右：**ノードプロパティパネル**。ノードの追加 / 削除、サブツリーの切り離し、自動レイアウトに対応。すべての変更は `Undo.RecordObject` + `EditorUtility.SetDirty` を通し、**Undo / Redo に完全対応しアセットを保存**します。キャンバスのパン / ズーム / 最後に開いた設定は `EditorPrefs` に永続化。
  - **「タグ」タブ**：上部の「タグ設定」区に**「Unlock 条件を自動書き込み」**トグルがあります（プロジェクト単位の設定。`ProjectSettings/NodeTreeEditorSettings.asset` に保存され、リポジトリ経由で共有）。オンのとき、キャンバスで「子ノードを追加 / 接続」すると、子ノードの `Unlock` ルールへ `NodeTree.NodeFinished(target = 親 ID)` 条件が自動で書き込まれます。
  - **右のノードプロパティパネル**：各タグごとに、Toolkit の `ConditionExpression` インライン描画器でそのタグの付与条件を編集できます（`NodeData.tagRules` の各ルールを `NodeTreeData.tags` 語彙に沿って表示）。各条件の下には「付いている間の説明」欄があります（1.10.0 以降、ローカライズ選択器付き）。下の「ノード説明（既定）」は、付いているタグにどれも説明がないときのフォールバックです。
  - **ビューポート操作**：ホイールは**カーソル位置を中心にズーム**、キャンバスの平行移動は**マウス中ボタンドラッグ**で行います。キャンバス下部には**常駐の操作説明バー**（黒地・半透明、白文字）を表示します。
  - **キャンバス空白部の右クリックメニュー**：ビューポートをリセット / すべてのノードを表示（全体が収まるようズーム）/ 開始ノードへ移動 / ここに新規ノードを作成（カーソル位置に配置。Undo 可）/ 自動レイアウト / グリッド吸着の切り替え。
  - **複数選択とバッチ編集（1.4.0 以降）**：
    - **矩形選択**：キャンバスの空白部で左ボタンを押しながらドラッグすると矩形選択（接触した時点で選択）。`Shift` で追加選択、`Ctrl` で選択反転。ドラッグ中は「離した後の選択結果」をそのままハイライト表示し、`Esc` で取り消せます。ノードのクリックでも同じ `Shift` / `Ctrl` 修飾が使えます。
    - **バッチ編集パネル**：2 つ以上を選択すると右パネルがバッチ表示に切り替わります。ノードタイプ / 備考 / 中央アイコン / キャンバス座標はフィールドごとに変更検査したうえで選択中の全ノードへ書き込み、値が異なる場合は `—` を表示。座標は X / Y の独立フィールドに分かれており、片方の軸に入力するとその軸で**整列**します。ノード名 / 説明と**共通**のカスタム属性（`(id, 型, 配列, 列挙型)` でノードタイプ schema の積集合を求める）は代表ノードを雛形として伝播します。状態タグ条件は代表ノードの条件を表示し「選択中すべてに適用」ボタンを備えますが、**自動では伝播しません**（タグごとの説明はバッチパネルにはなく、ノードごとに編集します）。ブロック全体が 1 回の Ctrl+Z で戻せます。
    - **バッチドラッグ**：選択中のいずれかをドラッグすると、全選択ノードが同じ変位で一緒に移動します（グリッド吸着は主ドラッグノードで一度だけ計算するため、相対レイアウトが崩れません）。
    - **バッチ削除**：`Delete` キーまたは右クリックメニューで選択中すべてを削除。確認も Undo も 1 回のみで、生き残った子孫は元の順序のまま最も近い生存祖先へ引き上げられます。
    - **整列 / 分布**：ツールバーに 左 / 水平中央 / 右、上 / 垂直中央 / 下 の整列と、水平 / 垂直の等間隔分布を追加。いずれも**ノード中心**基準で計算します。キャンバスの Y 軸は上向きのため「上揃え」は y の**最大値**を取ります。等間隔分布は両端を固定し、中間を均等配置します。
    - **矢印キーでの移動**：ノードを選択した状態で矢印キーを押すと、グリッド 1 マス分だけ移動します。吸着が有効な場合はその方向の**次のグリッド線**へ移動するため、グリッド上に無いノードは最初の 1 回で整列だけが行われます。複数選択時は主選択ノードから変位を 1 度だけ求めて全体へ適用するので、相対レイアウトは保たれます。テキスト入力中は矢印キーを横取りしません。
  - **グリッド設定（1.4.0 以降）**：ツールバーは「グリッド：[グリッド吸着][サイズ]」の並びです（UI の表記は中国語のまま）。サイズはグリッドの最小単位長で、`NodeTreeData.gridSize`（既定 20、1〜500 にクランプ、設定アセット経由で共有）に保存され、背景グリッド・ドラッグ吸着・矢印キーの移動量が共用します。
  - **保存状態（1.9.0 以降）**：ツールバーの設定アセット欄の右に「已保存 / 未保存」（保存済み / 未保存）と「保存」ボタンを表示します（UI の表記は中国語のまま）。変更がないときボタンはグレーアウトし、押すと現在の設定アセットだけを保存します。状態はアセットのダーティフラグを直接読むため、`Ctrl+S` など他の経路で保存しても同期されます。未保存の変更があるとウィンドウのタブに `*` が付き、ウィンドウを閉じるときや Unity 終了時に保存するか確認するダイアログが出ます。「保存しない」を選んでもウィンドウを閉じるだけで、変更はメモリに残り、次にプロジェクトを保存したときに書き込まれます。
- **`NodeDrawer`**（静的）：IMGUI + GL でノード形状（円 / 四角 / 多角形など）と接続線（直線 / ベジェ / 折れ線）を描画。`Repaint` 時のみ。
- **`NodeTreeCanvasState`**：キャンバスの操作状態（パン / ズーム / 選択 / ドラッグ）とキャンバス↔スクリーン座標の相互変換。
- **`NodeTreeDataEditor`**：`NodeTreeData` のカスタム Inspector。上部に「Node Tree Editor で編集」ボタンを追加。

---

## ラインシェーダー `NodeTree/NodeLineFlow`

URP 透明の**流光ライン**シェーダー：メインテクスチャ + フローテクスチャの UV スクロール、エッジフェード（`_EdgeFade`）、グロー（`_Glow`）、全体アルファ（`_Alpha`）、流光カラー（HDR）。このシェーダーを使うマテリアルをノードタイプの `LineTypeData.material` に設定すると、その**子（ターゲット）タイプ**へ向かう接続線が動的な流光を示します。

---

## 連携と依存

- **`com.ale.toolkit`**（必須）：ランタイム UI のプール化は `ToolkitPool` / `ToolkitGameObjectPool` / `IPoolable` に基づきます。
- **ローカライズ**（`com.ale.toolkit` 経由）：ノード名 / 説明は `AttributeValue`(Text) が担う（プレーンテキスト + 任意のローカライズ表/エントリ参照）。プロジェクトが toolkit の `ATK_LOCALIZATION` マクロを有効化すると `ResolveText()` は多言語テキストを優先、無効時はプレーンにフォールバック。本プラグイン自体にローカライズマクロは不要で、`Unity.Localization` に直接依存しません。
- **ホバーポップアップのフェード**（内蔵）：`com.ale.toolkit` の中央 Tween（`ToolkitTween.FadeCanvasGroup`）ベース。常に利用可能で、DOTween は不要。
- **URP**：流光ラインシェーダーは Universal Render Pipeline 対応。

> インストールと動作環境は[プロジェクトルート README](../../README_JA.md) を参照してください。

---

## ライセンス

[MIT](LICENSE.md) © 2026 Ale
