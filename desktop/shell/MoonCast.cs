// 小月投屏 · 贴边小壳 (MoonCast) v3
// v1/v2 都在跟页面自己的「对话框布局」较劲（48px 头部、居中留白、画布被裁），结果总是差一截。
// v3 换思路：注入一段 CSS 把投屏画面做成「全屏铺满」（100vw/100vh、去掉头部与内边距），
//            窗口按源流比例开满屏高 —— 窗口比例 == 视频比例，画面必然完整且无黑边。
// 附带：远程调试端口 9222（本机回环，我自己能连上量尺寸/截图）+ 贴合后自动存一张窗口截图。
// 编译：csc /target:winexe /platform:x64 /out:MoonCast.exe /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.Web.WebView2.Core.dll /r:Microsoft.Web.WebView2.WinForms.dll MoonCast3.cs
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MoonCast
{
    static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main()
        {
            try { SetProcessDPIAware(); } catch { }
            string envUrl = Environment.GetEnvironmentVariable("MOONCAST_URL");
            if (!string.IsNullOrEmpty(envUrl)) MainForm.AppUrl = envUrl;
            string[] argv = Environment.GetCommandLineArgs();
            if (argv.Length > 1 && !string.IsNullOrEmpty(argv[1])) MainForm.AppUrl = argv[1];
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    class MainForm : Form
    {
        // 入口地址优先级：命令行第一个参数 > 环境变量 MOONCAST_URL > 下面这个默认值
        // （默认值是作者家里那套的入口，按自己的拓扑改，或用参数/环境变量覆盖）
        internal static string AppUrl = "https://192.168.5.2:9443/";

        // 全屏铺满：对话框贴满视口、去掉头部与内边距、画布 100vw/100vh。
        // 只在 html.mc-bleed 下生效，未连设备时页面照旧。
        const string BleedCss =
            "html.mc-bleed body{overflow:hidden!important;background:#0b0b0d!important;margin:0!important;}" +
            "html.mc-bleed dialog.connect-modal{inset:0!important;margin:0!important;left:0!important;top:0!important;" +
            "width:100vw!important;height:100vh!important;max-width:none!important;max-height:none!important;" +
            "border:0!important;border-radius:0!important;padding:0!important;background:#0b0b0d!important;}" +
            "html.mc-bleed dialog.connect-modal .modal-header{display:none!important;}" +
            "html.mc-bleed dialog.connect-modal .modal-frame," +
            "html.mc-bleed dialog.connect-modal .modal-body," +
            "html.mc-bleed dialog.connect-modal .device-view{" +
            "width:100%!important;height:100%!important;max-width:none!important;max-height:none!important;" +
            "padding:0!important;margin:0!important;border:0!important;border-radius:0!important;background:#0b0b0d!important;}" +
            // 视频层：铺满视口，但不再吃鼠标（否则会盖住触摸层 -> 点画面没反应）
            "html.mc-bleed canvas.video-layer{position:fixed!important;left:0!important;top:0!important;" +
            "width:100vw!important;height:100vh!important;max-width:none!important;max-height:none!important;" +
            "border-radius:0!important;margin:0!important;padding:0!important;pointer-events:none!important;z-index:1!important;}" +
            // 触摸层：跟视频层完全重合，并且要能收点击
            "html.mc-bleed canvas.touch-layer{position:fixed!important;left:0!important;top:0!important;" +
            "width:100vw!important;height:100vh!important;max-width:none!important;max-height:none!important;" +
            "border-radius:0!important;margin:0!important;padding:0!important;" +
            "pointer-events:auto!important;z-index:2!important;touch-action:none!important;}" +
            // 侧栏（工具栏抽屉）和它的遮罩永远在触摸层之上
            "html.mc-bleed dialog.connect-modal .control-buttons-list{z-index:30!important;}" +
            "html.mc-bleed dialog.connect-modal .x-side-backdrop{z-index:20!important;}" +
            // 抽屉展开时让触摸层让路，避免挡住工具栏按钮
            "html.mc-bleed.x-side canvas.touch-layer{pointer-events:none!important;}" +
            "html.mc-bleed dialog.connect-modal::backdrop{background:#0b0b0d!important;}";

        private WebView2 wv;
        private Timer timer;
        private string lastSrc = "";
        private string logPath;
        private string shotPath;
        private bool ready;
        private bool shotPending;

        public MainForm()
        {
            string appDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoonCast");
            Directory.CreateDirectory(appDir);
            logPath = Path.Combine(appDir, "log.txt");
            shotPath = Path.Combine(appDir, "shot.png");

            Text = "小月投屏";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(440, 900);
            MinimumSize = new Size(120, 200);
            BackColor = Color.FromArgb(11, 11, 13);
            DoubleBuffered = true;

            wv = new WebView2();
            wv.Dock = DockStyle.Fill;
            wv.DefaultBackgroundColor = Color.FromArgb(11, 11, 13);
            Controls.Add(wv);

            Load += OnLoaded;
            KeyPreview = true;
            KeyDown += OnKeyDown;

            Log("== app start v4, url=" + AppUrl);
        }

        private void Log(string s)
        {
            try
            {
                File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        private async void OnLoaded(object sender, EventArgs e)
        {
            try
            {
                string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoonCast", "wv2");
                // 只绑回环，方便我自己用 CDP 量尺寸 / 截图
                CoreWebView2EnvironmentOptions opt = new CoreWebView2EnvironmentOptions("--remote-debugging-port=9222");
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, dataDir, opt);
                await wv.EnsureCoreWebView2Async(env);

                wv.CoreWebView2.ServerCertificateErrorDetected += delegate (object s2, CoreWebView2ServerCertificateErrorDetectedEventArgs a2)
                {
                    a2.Action = CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
                };

                CoreWebView2Settings st = wv.CoreWebView2.Settings;
                st.AreDefaultContextMenusEnabled = false;
                st.AreDevToolsEnabled = false;
                st.IsStatusBarEnabled = false;
                st.IsZoomControlEnabled = false;
                st.IsPasswordAutosaveEnabled = false;
                st.IsGeneralAutofillEnabled = false;

                ready = true;
                wv.CoreWebView2.Navigate(AppUrl);
                Log("navigate " + AppUrl);

                timer = new Timer();
                timer.Interval = 400;
                timer.Tick += delegate { Poll(); };
                timer.Start();
            }
            catch (Exception ex)
            {
                Log("INIT ERROR: " + ex.Message);
                MessageBox.Show("初始化 WebView2 失败：" + ex.Message, "小月投屏", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F5)
            {
                lastSrc = "";
                try { if (wv.CoreWebView2 != null) wv.CoreWebView2.Reload(); } catch { }
                e.Handled = true;
            }
            else if (e.Control && e.Shift && e.KeyCode == Keys.F)
            {
                lastSrc = "";
                Log("re-fit requested");
                e.Handled = true;
            }
            else if (e.Control && e.Shift && e.KeyCode == Keys.S)
            {
                SaveShot("manual");
                e.Handled = true;
            }
            else if (e.Control && e.Shift && e.KeyCode == Keys.I)
            {
                MessageBox.Show("小月投屏（贴边壳 v3）\n\nF5 重新加载\nCtrl+Shift+F 重新贴合\nCtrl+Shift+S 存一张截图\n日志：" + logPath + "\n截图：" + shotPath, "小月投屏");
                e.Handled = true;
            }
        }

        private void SaveShot(string tag)
        {
            try
            {
                Rectangle r = Bounds;
                using (Bitmap bmp = new Bitmap(r.Width, r.Height))
                {
                    using (Graphics g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, r.Size);
                    bmp.Save(shotPath, ImageFormat.Png);
                }
                Log("shot saved (" + tag + ") " + r.Width + "x" + r.Height);
            }
            catch (Exception ex) { Log("shot error: " + ex.Message); }
        }

        private async void Poll()
        {
            if (!ready || wv.CoreWebView2 == null) return;

            string js =
                "(function(){" +
                "var id='mc-bleed-style';" +
                "if(!document.getElementById(id)){var s=document.createElement('style');s.id=id;s.textContent=" + JsonStr(BleedCss) + ";document.head.appendChild(s);}" +
                "document.documentElement.classList.add('mc-bleed');" +
                "var c=document.querySelector('canvas.video-layer');if(!c)return '';" +
                "var r=c.getBoundingClientRect();if(!r.width||!r.height)return '';" +
                "return innerWidth+'|'+innerHeight+'|'+r.left.toFixed(1)+'|'+r.top.toFixed(1)+'|'+r.width.toFixed(1)+'|'+r.height.toFixed(1)+'|'+c.width+'|'+c.height;})()";

            string raw;
            try { raw = await wv.ExecuteScriptAsync(js); }
            catch { return; }

            if (shotPending) { shotPending = false; SaveShot("auto"); }

            if (string.IsNullOrEmpty(raw)) return;
            raw = raw.Trim();
            if (raw.Length < 6) return;
            if (raw[0] == '"') raw = raw.Substring(1, raw.Length - 2);

            string[] p = raw.Split('|');
            if (p.Length != 8) return;

            double innerW, innerH, left, top, w, h;
            if (!double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out innerW)) return;
            if (!double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out innerH)) return;
            if (!double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out left)) return;
            if (!double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out top)) return;
            if (!double.TryParse(p[4], NumberStyles.Float, CultureInfo.InvariantCulture, out w)) return;
            if (!double.TryParse(p[5], NumberStyles.Float, CultureInfo.InvariantCulture, out h)) return;
            if (w < 100 || h < 200) return;

            string src = p[6] + "x" + p[7];
            if (src == lastSrc) return;

            double srcW, srcH;
            if (!double.TryParse(p[6], NumberStyles.Float, CultureInfo.InvariantCulture, out srcW)) return;
            if (!double.TryParse(p[7], NumberStyles.Float, CultureInfo.InvariantCulture, out srcH)) return;

            // 窗口按「源流比例」开满可用高度；CSS 已让画布铺满视口 -> 画面完整、零黑边
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int chromeH = Height - ClientSize.Height;          // 标题栏+边框
            int chromeW = Width - ClientSize.Width;
            int clientH = wa.Height - chromeH - 4;              // 客户区高度拉满可用屏幕
            int clientW = (int)Math.Round(clientH * (srcW / srcH));
            if (clientW + chromeW > wa.Width)
            {
                clientW = wa.Width - chromeW;
                clientH = (int)Math.Round(clientW * (srcH / srcW));
            }
            int tgtW = clientW + chromeW;
            int tgtH = clientH + chromeH;

            lastSrc = src;
            Size s2 = new Size(tgtW, tgtH);
            if (Size != s2) Size = s2;                          // 窗口外框尺寸（含边框）
            ShotLater();

            Log("fit src=" + src + " -> window=" + tgtW + "x" + tgtH + "  client=" + clientW + "x" + clientH
                + "  inner=" + F(innerW) + "x" + F(innerH)
                + "  canvas=" + F(w) + "x" + F(h) + " @" + F(left) + "," + F(top) + "  (before fit)");
        }

        private void ShotLater()
        {
            // 贴合后 1.2s 自动存一张，方便我远程核对
            Timer t = new Timer();
            t.Interval = 1200;
            t.Tick += delegate
            {
                t.Stop();
                t.Dispose();
                shotPending = true;
            };
            t.Start();
        }

        private static string JsonStr(string s)
        {
            StringBuilder sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else sb.Append(c);
            }
            sb.Append("\"");
            return sb.ToString();
        }

        private static string F(double d)
        {
            return d.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }
}
