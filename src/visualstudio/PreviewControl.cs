using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json.Linq;

namespace Dspre.Viewer.VisualStudio
{
    /// <summary>The tool window's content: the VS Code panel page in WebView2.</summary>
    internal sealed class PreviewControl : Grid
    {
        // Media comes from disk, the page from memory (filled each start).
        private const string MediaHost = "dspre-preview.local";
        private const string PageUri = "https://dspre-page.local/index.html";

        private readonly WebView2 _web = new WebView2();
        private string _page;

        public PreviewControl()
        {
            Children.Add(_web);
        }

        public event Action<JObject> Received;

        public async Task StartAsync(string mediaDir, string themeCss)
        {
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSPRE XAML Preview", "webview");
            CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, data);
            await _web.EnsureCoreWebView2Async(env);
            CoreWebView2 core = _web.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping(MediaHost, mediaDir, CoreWebView2HostResourceAccessKind.Allow);
            string media = $"https://{MediaHost}/";
            string csp = string.Join(";", "default-src 'none'", "img-src data:", $"style-src {media} 'unsafe-inline'", $"script-src {media}");
            string Fill(string name) => name switch
            {
                "csp" => csp,
                "media" => media,
                "head" => $"<style id=\"theme-colours\">{themeCss}</style>\n<script src=\"{media}bridge.js\"></script>",
                _ => "",
            };
            string template = File.ReadAllText(Path.Combine(mediaDir, "panel.html"));
            _page = System.Text.RegularExpressions.Regex.Replace(template, @"\{\{(\w+)\}\}", m => Fill(m.Groups[1].Value));
            core.AddWebResourceRequestedFilter(PageUri, CoreWebView2WebResourceContext.Document);
            core.WebResourceRequested += (s, e) =>
            {
                // No charset here: the page's meta tag sets it.
                MemoryStream body = new MemoryStream(Encoding.UTF8.GetBytes(_page));
                e.Response = core.Environment.CreateWebResourceResponse(body, 200, "OK", "Content-Type: text/html");
            };
            core.WebMessageReceived += (s, e) =>
            {
                JObject message;
                try { message = JObject.Parse(e.WebMessageAsJson); }
                catch (Newtonsoft.Json.JsonException) { return; }
                Received?.Invoke(message);
            };
            core.Navigate(PageUri);
        }

        public void Post(JObject message) => _web.CoreWebView2?.PostWebMessageAsJson(message.ToString(Newtonsoft.Json.Formatting.None));
    }
}
