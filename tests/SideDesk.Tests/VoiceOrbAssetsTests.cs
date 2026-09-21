using System;
using System.Collections.Generic;
using System.Resources;
using SideDesk.Controls;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// 语音圆钮（#83）的随包资源断言：
    /// 圆钮以 pack URI 取用 Logo，而 pack URI 只认 WPF 资源（.g.resources）——
    /// 只写 ApplicationIcon 时图标在 Win32 资源段里，pack URI 取不到（静默退化为无 Logo）。
    /// 这里把"Logo 真的随包可用"钉成回归门禁：谁删了 csproj 的 Resource 登记，这里就红。
    /// </summary>
    public class VoiceOrbAssetsTests
    {
        /// <summary>圆钮用到的 WPF 资源路径（与 VoiceOrbButton.TryLoadLogo 的 pack URI 一致）。</summary>
        private const string LogoResource = "main.ico";

        [Fact]
        public void 圆钮Logo_随包且可被WPF资源清单枚举到()
        {
            var asm = typeof(VoiceOrbButton).Assembly;
            using var stream = asm.GetManifestResourceStream("SideDesk.g.resources");
            Assert.NotNull(stream);

            var names = new List<string>();
            using var reader = new ResourceReader(stream!);
            foreach (System.Collections.DictionaryEntry e in reader) names.Add((string)e.Key);

            Assert.Contains(LogoResource, names);
        }
    }
}
