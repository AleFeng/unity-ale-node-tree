using System.Reflection;
using Ale.NodeTree.Runtime;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace Ale.NodeTree.Tests
{
    /// <summary><see cref="UIScrollingBackground"/> 的 Screen 视口按根画布缩放换算。</summary>
    public class ScrollingBackgroundViewportTests
    {
        private GameObject _bgGo, _canvasGo;

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_bgGo);
            Object.DestroyImmediate(_canvasGo);
        }

        /// <summary>UI 框架先实例化、再挂到画布下：Awake 时没有画布，挂上后视口仍要按画布缩放换算。</summary>
        [Test]
        public void ScreenViewport_ParentedAfterAwake_UsesCanvasScale()
        {
            Assume.That(Screen.width > 0 && Screen.height > 0, "取不到屏幕尺寸");

            _bgGo = new GameObject("Bg", typeof(RectTransform), typeof(RawImage));
            _bgGo.GetComponent<RectTransform>().sizeDelta = new Vector2(100f, 100f);
            var bg = _bgGo.AddComponent<UIScrollingBackground>();
            bg.ViewportMode = EViewportMode.Screen;
            // 编辑模式不自动调 Awake / OnEnable，照运行时的次序手动调
            typeof(UIScrollingBackground).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(bg, null);
            bg.Refit();

            _canvasGo = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            var canvas = _canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.scaleFactor = 2f;
            _bgGo.transform.SetParent(_canvasGo.transform, false);
            bg.Refit();

            var expected = new Vector2(Screen.width, Screen.height) / 2f;
            Assert.That(_bgGo.GetComponent<RectTransform>().sizeDelta, Is.EqualTo(expected));
        }
    }
}
