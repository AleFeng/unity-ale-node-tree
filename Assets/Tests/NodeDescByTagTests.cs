using System.Collections.Generic;
using Ale.NodeTree.Runtime;
using NUnit.Framework;
using UnityEngine;

namespace Ale.NodeTree.Tests
{
    /// <summary>按状态标签取节点描述（<see cref="NodeData.ResolveDescText"/>）。</summary>
    public class NodeDescByTagTests
    {
        private sealed class FakeState : INodeTreeStateSource
        {
            public readonly HashSet<string> Tags = new HashSet<string>();
            public bool HasTag(string nodeId, string tag) => Tags.Contains(tag);
        }

        private NodeTreeData _config;
        private NodeData _node;
        private FakeState _state;

        [SetUp]
        public void SetUp()
        {
            _config = ScriptableObject.CreateInstance<NodeTreeData>();
            _config.tags = new List<NodeTagData>
            {
                new NodeTagData { tagName = "Unlock" },
                new NodeTagData { tagName = "Finished" },
                new NodeTagData { tagName = "Seen" },
            };
            _node = new NodeData { nodeId = "n1" };
            _node.nodeDesc.SetTextValue(0, "默认");
            _node.RebuildTagRules(_config);
            _node.GetTagRule("Unlock").description.SetTextValue(0, "可进入");
            _node.GetTagRule("Finished").description.SetTextValue(0, "已读完");
            _node.GetTagRule("Seen").description.SetTextValue(0, "  "); // 只有空白 = 没写
            _state = new FakeState();
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_config);

        private string Resolve() => _node.ResolveDescText(_config, _state);

        [Test]
        public void NoTag_FallsBackToNodeDesc()
        {
            Assert.AreEqual("默认", Resolve());
        }

        [Test]
        public void OneTag_UsesItsDescription()
        {
            _state.Tags.Add("Unlock");
            Assert.AreEqual("可进入", Resolve());
        }

        [Test]
        public void SeveralTags_LaterInVocabularyWins()
        {
            _state.Tags.Add("Unlock");
            _state.Tags.Add("Finished");
            Assert.AreEqual("已读完", Resolve());

            // 顺序看词表而不是 tagRules：把 Unlock 挪到词表末尾，它就胜出
            var unlock = _config.tags[0];
            _config.tags.RemoveAt(0);
            _config.tags.Add(unlock);
            Assert.AreEqual("可进入", Resolve());
        }

        [Test]
        public void TagWithoutDescription_DoesNotOverride()
        {
            _state.Tags.Add("Seen");
            Assert.AreEqual("默认", Resolve());

            _state.Tags.Add("Unlock");
            Assert.AreEqual("可进入", Resolve(), "Seen 靠后但描述只有空白，轮到 Unlock");
        }

        [Test]
        public void EmptyNodeDesc_UntaggedNodeHasNoDescription()
        {
            // 剧情回顾的用法：只给某个标签写描述、nodeDesc 留空，挂上标签前就没有描述（弹窗不弹）
            _node.nodeDesc.SetTextValue(0, "");
            Assert.AreEqual("", Resolve());
            _state.Tags.Add("Finished");
            Assert.AreEqual("已读完", Resolve());
        }

        [Test]
        public void NoConfigOrState_UsesNodeDesc()
        {
            _state.Tags.Add("Unlock");
            Assert.AreEqual("默认", _node.ResolveDescText(null, _state));
            Assert.AreEqual("默认", _node.ResolveDescText(_config, null));
        }
    }
}
