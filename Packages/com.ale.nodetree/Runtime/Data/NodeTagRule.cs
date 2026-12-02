using System;
using Ale.Condition;
using Ale.Toolkit.Runtime;
using UnityEngine;

namespace Ale.NodeTree.Runtime
{
    /// <summary>
    /// 逐节点的标签规则：某标签在本节点挂上的条件门槛，以及挂上后本节点显示的描述。
    /// 存储在 <see cref="NodeData.tagRules"/>，由 <see cref="NodeData.RebuildTagRules"/> 随
    /// <see cref="NodeTreeData.tags"/> 词表自动同步（每个标签一条）。
    /// <para><see cref="condition"/> 用 Toolkit 的 <see cref="ConditionExpression"/> 承载，空表达式=无门槛（恒通过）。</para>
    /// <para><see cref="description"/> 按标签覆盖 <see cref="NodeData.nodeDesc"/>，取用规则见 <see cref="NodeData.ResolveDescText"/>。</para>
    /// </summary>
    [Serializable]
    public class NodeTagRule
    {
        [Tooltip("标签名：对应 NodeTreeData.tags 中的某个 NodeTagData.tagName。")]
        public string tagName;

        [Tooltip("挂载该标签的条件（两级 AND/OR 表达式）。空表达式=无条件通过。")]
        public ConditionExpression condition = new ConditionExpression();

        [Tooltip("节点挂着该标签时显示的描述: AttributeValue(Text)，纯文本 fallback + 可选本地化引用。" +
                 "留空则不覆盖；同时挂着多个写了描述的标签时，标签词表里靠后的优先；都没有时用节点描述 nodeDesc。")]
        public AttributeValue description = new AttributeValue(EFieldType.Text);

        public NodeTagRule() { }

        public NodeTagRule(string tagName)
        {
            this.tagName = tagName;
        }
    }
}
