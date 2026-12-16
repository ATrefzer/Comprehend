using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace DiagramViewer
{
    public partial class MainWindow : Window
    {
        private const string VirtualHostName = "viewer.local";
        private ViewerLaunchRequest _request;
        private bool _isWebViewReady;

        public MainWindow(ViewerLaunchRequest request)
        {
            InitializeComponent();
            _request = request;
            Title = request.Title;
            Loaded += MainWindow_Loaded;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                string assetDir = EnsureViewerHtmlWritten();
                string userDataDir = Path.Combine(Path.GetTempPath(), "Comprehend.DiagramViewer.WebView2");
                Directory.CreateDirectory(userDataDir);

                var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
                await WebView.EnsureCoreWebView2Async(env);

                WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    VirtualHostName,
                    assetDir,
                    CoreWebView2HostResourceAccessKind.Allow);

                WebView.CoreWebView2.WebMessageReceived += CoreWebView2_WebMessageReceived;
                WebView.CoreWebView2.NavigationCompleted += CoreWebView2_NavigationCompleted;

                WebView.CoreWebView2.Navigate($"https://{VirtualHostName}/viewer.html");
            }
            catch (Exception ex)
            {
                StatusText.Text = "WebView2 initialization failed";
                MessageBox.Show($"Failed to initialize DiagramViewer:\n{ex.Message}", "Diagram Viewer Error");
            }
        }

        private void CoreWebView2_NavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.IsSuccess)
            {
                _isWebViewReady = true;
                SendCurrentSvgToWebView();
            }
        }

        private void CoreWebView2_WebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                var root = doc.RootElement;
                string type = root.GetProperty("type").GetString();

                if (type == "rendered")
                {
                    StatusText.Text = "Wheel = zoom | Drag / PgUp / PgDn = pan";
                }
                else if (type == "error")
                {
                    string msg = root.GetProperty("message").GetString();
                    StatusText.Text = $"Render error: {msg}";
                }
            }
            catch
            {
                // Ignore malformed messages
            }
        }

        private void SendCurrentSvgToWebView()
        {
            if (!_isWebViewReady || _request == null)
            {
                return;
            }

            StatusText.Text = "Loading SVG...";
            var payload = JsonSerializer.Serialize(new
            {
                type = "renderSvg",
                content = _request.SvgContent ?? string.Empty
            });
            WebView.CoreWebView2.PostWebMessageAsJson(payload);
        }

        private static string EnsureViewerHtmlWritten()
        {
            string assetDir = Path.Combine(Path.GetTempPath(), "Comprehend.DiagramViewer.Assets");
            Directory.CreateDirectory(assetDir);

            string htmlPath = Path.Combine(assetDir, "viewer.html");
            File.WriteAllText(htmlPath, ViewerHtml, Encoding.UTF8);
            return assetDir;
        }

        private async void ZoomIn_OnClick(object sender, RoutedEventArgs e) => await RunJsAsync("window.viewerZoom(1.25);");
        private async void ZoomOut_OnClick(object sender, RoutedEventArgs e) => await RunJsAsync("window.viewerZoom(0.8);");
        private async void Fit_OnClick(object sender, RoutedEventArgs e) => await RunJsAsync("window.viewerFit();");
        private async void ResetZoom_OnClick(object sender, RoutedEventArgs e) => await RunJsAsync("window.viewerReset();");

        private Task RunJsAsync(string script)
        {
            return _isWebViewReady
                ? WebView.CoreWebView2.ExecuteScriptAsync(script)
                : Task.CompletedTask;
        }

        private void OpenFile_OnClick(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Filter = "SVG Diagrams (*.svg)|*.svg|All files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                string content = File.ReadAllText(dlg.FileName, Encoding.UTF8);
                _request = new ViewerLaunchRequest
                {
                    Title = $"Diagram Viewer - {Path.GetFileName(dlg.FileName)}",
                    SvgContent = content,
                    SourceFilePath = dlg.FileName
                };
                Title = _request.Title;
                SendCurrentSvgToWebView();
            }
        }

        private void CopySource_OnClick(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_request?.SvgContent))
            {
                Clipboard.SetText(_request.SvgContent);
                StatusText.Text = "SVG copied to clipboard.";
            }
        }

        private void SaveSvg_OnClick(object sender, RoutedEventArgs e)
        {
            string svg = _request?.SvgContent;
            if (string.IsNullOrEmpty(svg))
            {
                MessageBox.Show("No SVG available yet.", "Save SVG");
                return;
            }

            var dlg = new SaveFileDialog
            {
                Filter = "SVG Image (*.svg)|*.svg",
                FileName = Path.ChangeExtension(Path.GetFileName(_request?.SourceFilePath ?? "sequence"), ".svg")
            };
            if (dlg.ShowDialog() == true)
            {
                File.WriteAllText(dlg.FileName, svg, Encoding.UTF8);
                StatusText.Text = $"Saved: {Path.GetFileName(dlg.FileName)}";
            }
        }

        private void OpenInBrowser_OnClick(object sender, RoutedEventArgs e)
        {
            string svg = _request?.SvgContent;
            if (string.IsNullOrEmpty(svg))
            {
                return;
            }

            string tempSvg = Path.Combine(Path.GetTempPath(), $"diagram_{DateTime.Now:yyyyMMdd_HHmmss}.svg");
            File.WriteAllText(tempSvg, svg, Encoding.UTF8);
            Process.Start(new ProcessStartInfo(tempSvg) { UseShellExecute = true });
        }

        private const string ViewerHtml = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<title>Diagram Viewer</title>
<style>
  html, body {
    margin: 0;
    padding: 0;
    width: 100%;
    height: 100%;
    overflow: hidden;
    background: #ffffff;
    font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif;
  }
  #viewport {
    width: 100%;
    height: 100%;
    overflow: hidden;
    cursor: grab;
    position: relative;
  }
  #viewport.dragging {
    cursor: grabbing;
  }
  #stage {
    transform-origin: 0 0;
    position: absolute;
    top: 0;
    left: 0;
    padding: 16px;
  }
  #errorBox {
    display: none;
    margin: 24px;
    padding: 16px;
    border: 1px solid #f5c2c7;
    background: #f8d7da;
    color: #842029;
    white-space: pre-wrap;
    font-family: Consolas, monospace;
    border-radius: 6px;
  }
</style>
</head>
<body>
  <div id="errorBox"></div>
  <div id="viewport">
    <div id="stage"></div>
  </div>
  <script>
    const viewport = document.getElementById('viewport');
    const stage = document.getElementById('stage');
    const errorBox = document.getElementById('errorBox');

    let scale = 1.0;
    let tx = 0;
    let ty = 0;
    let dragging = false;
    let lastX = 0;
    let lastY = 0;
    let stickyHeaders = null;
    let headerTop = 0;
    let headerHeight = 0;
    let svgTotalHeight = 0;
    const stagePad = 16;

    function updateStickyHeaders() {
      if (!stickyHeaders || svgTotalHeight <= 0) return;
      // Viewport top in SVG user coordinates
      const viewTopInSvg = (-ty) / scale - stagePad;
      const desiredTop = viewTopInSvg + (8 / scale);
      const maxShift = Math.max(0, svgTotalHeight - headerTop - headerHeight * 2.5);
      const shiftY = Math.min(maxShift, Math.max(0, desiredTop - headerTop));
      if (shiftY > 0.5) {
        stickyHeaders.setAttribute('transform', `translate(0, ${shiftY.toFixed(2)})`);
      } else {
        stickyHeaders.removeAttribute('transform');
      }
    }

    function applyTransform() {
      stage.style.transform = `translate(${tx}px, ${ty}px) scale(${scale})`;
      updateStickyHeaders();
    }

    window.viewerZoom = function(factor, cx, cy) {
      const rect = viewport.getBoundingClientRect();
      const pivotX = cx !== undefined ? cx : rect.width / 2;
      const pivotY = cy !== undefined ? cy : rect.height / 2;
      const nextScale = Math.min(20, Math.max(0.02, scale * factor));
      const ratio = nextScale / scale;
      tx = pivotX - (pivotX - tx) * ratio;
      ty = pivotY - (pivotY - ty) * ratio;
      scale = nextScale;
      applyTransform();
    };

    window.viewerReset = function() {
      scale = 1.0;
      tx = 0;
      ty = 0;
      applyTransform();
    };

    window.viewerFit = function() {
      const svg = stage.querySelector('svg');
      if (!svg) return;
      const vRect = viewport.getBoundingClientRect();
      stage.style.transform = 'none';
      if (stickyHeaders) stickyHeaders.removeAttribute('transform');
      const sRect = svg.getBoundingClientRect();
      if (sRect.width <= 0 || sRect.height <= 0) return;
      const pad = 32;
      scale = Math.min(1.25, Math.min((vRect.width - pad) / sRect.width, (vRect.height - pad) / sRect.height));
      const offsetX = sRect.left - vRect.left;
      const offsetY = sRect.top - vRect.top;
      tx = Math.max(pad / 2, (vRect.width - sRect.width * scale) / 2) - offsetX * scale;
      ty = pad / 2 - offsetY * scale;
      applyTransform();
    };

    function initialLayout() {
      const svg = stage.querySelector('svg');
      if (!svg) return;
      const vRect = viewport.getBoundingClientRect();
      stage.style.transform = 'none';
      if (stickyHeaders) stickyHeaders.removeAttribute('transform');
      const sRect = svg.getBoundingClientRect();
      if (sRect.width <= 0 || sRect.height <= 0) return;

      const pad = 32;
      const fitBoth = Math.min((vRect.width - pad) / sRect.width, (vRect.height - pad) / sRect.height);
      const fitWidth = Math.min(1.0, (vRect.width - pad) / sRect.width);

      // For very tall diagrams, open readable at width-fit aligned to the top instead of microscopic full-height fit
      if (fitBoth < 0.55 && sRect.height > sRect.width * 1.3) {
        scale = Math.max(0.2, fitWidth);
      } else {
        scale = Math.min(1.1, fitBoth);
      }

      const offsetX = sRect.left - vRect.left;
      const offsetY = sRect.top - vRect.top;
      tx = Math.max(pad / 2, (vRect.width - sRect.width * scale) / 2) - offsetX * scale;
      ty = pad / 2 - offsetY * scale;
      applyTransform();
    }

    viewport.addEventListener('wheel', (e) => {
      e.preventDefault();
      if (e.shiftKey) {
        ty -= e.deltaY;
        applyTransform();
        return;
      }
      const factor = e.deltaY < 0 ? 1.15 : 1 / 1.15;
      window.viewerZoom(factor, e.clientX, e.clientY);
    }, { passive: false });

    viewport.addEventListener('mousedown', (e) => {
      if (e.button !== 0) return;
      dragging = true;
      lastX = e.clientX;
      lastY = e.clientY;
      viewport.classList.add('dragging');
    });

    window.addEventListener('mousemove', (e) => {
      if (!dragging) return;
      tx += (e.clientX - lastX);
      ty += (e.clientY - lastY);
      lastX = e.clientX;
      lastY = e.clientY;
      applyTransform();
    });

    window.addEventListener('mouseup', () => {
      dragging = false;
      viewport.classList.remove('dragging');
    });

    window.addEventListener('keydown', (e) => {
      const step = 80;
      const page = viewport.clientHeight * 0.8;
      if (e.key === 'ArrowDown') { ty -= step; applyTransform(); }
      else if (e.key === 'ArrowUp') { ty += step; applyTransform(); }
      else if (e.key === 'ArrowRight') { tx -= step; applyTransform(); }
      else if (e.key === 'ArrowLeft') { tx += step; applyTransform(); }
      else if (e.key === 'PageDown') { ty -= page; applyTransform(); }
      else if (e.key === 'PageUp') { ty += page; applyTransform(); }
      else if (e.key === 'Home') { ty = 0; applyTransform(); }
    });

    function renderSvg(svgText) {
      errorBox.style.display = 'none';
      stage.innerHTML = svgText || '';
      const svg = stage.querySelector('svg');
      if (!svg) {
        errorBox.textContent = 'Invalid SVG input.';
        errorBox.style.display = 'block';
        window.chrome.webview.postMessage({ type: 'error', message: 'Invalid SVG input' });
        return;
      }

      stickyHeaders = svg.querySelector('g.seq-headers');
      headerTop = parseFloat(svg.getAttribute('data-header-top') || '0') || 0;
      headerHeight = parseFloat(svg.getAttribute('data-header-height') || '36') || 36;
      const vb = svg.viewBox && svg.viewBox.baseVal;
      svgTotalHeight = (vb && vb.height > 0) ? vb.height : (parseFloat(svg.getAttribute('height') || '0') || 0);

      initialLayout();
      window.chrome.webview.postMessage({ type: 'rendered' });
    }

    window.chrome.webview.addEventListener('message', (event) => {
      const msg = event.data;
      if (!msg) return;
      if (msg.type === 'renderSvg') {
        renderSvg(msg.content || '');
      }
    });
  </script>
</body>
</html>
""";
    }
}
