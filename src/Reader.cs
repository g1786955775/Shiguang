using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Shiguang
{
    // No host bridge in the remote browser. Observe only the chosen profile's posts.
    internal sealed class Reader : Form
    {
        readonly WebView2 view = new WebView2 { Dock = DockStyle.Fill };
        readonly Timer timer = new Timer { Interval = 2200 };
        readonly Label info = new Label { AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        readonly Button pause = new Button { Text = "暂停滚动", AutoSize = true, Dock = DockStyle.Fill };
        readonly string start;
        readonly Action<AlbumPage> consume;
        readonly Func<string> counts;
        readonly string scroll = Program.Resource("scroll.js");
        string author;
        DateTime last = DateTime.UtcNow;
        readonly HashSet<string> received = new HashSet<string>();
        readonly HashSet<string> failed = new HashSet<string>();
        int pending, generation, sequence, latest;
        ulong navigation;
        bool scrolling, paused, closing, any, end;
        public bool Completed { get { return any && end && received.Contains("0") && failed.Count == 0 && pending == 0; } }
        public string Author { get { return author; } }

        public Reader(string url, Action<AlbumPage> onPage, Func<string> getCounts)
        {
            start = url;
            author = Links.Author(new Uri(url));
            consume = onPage;
            counts = getCounts;
            Text = "拾光   /   抖音主页";
            StartPosition = FormStartPosition.CenterParent;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            BackColor = Color.FromArgb(241, 246, 241);
            ForeColor = Color.FromArgb(20, 60, 50);
            ClientSize = new Size(1060, 700);
            MinimumSize = new Size(760, 460);
            var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 64, ColumnCount = 4, RowCount = 1, Padding = new Padding(14, 8, 10, 8) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var refresh = new Button { Text = "重新载入", AutoSize = true, Dock = DockStyle.Fill };
            var done = new Button { Text = "结束读取", AutoSize = true, Dock = DockStyle.Fill, BackColor = ForeColor, ForeColor = Color.White };
            top.Controls.Add(info);
            foreach (var b in new [] { refresh, pause, done }) {
                top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 0;
                b.Padding = new Padding(6, 0, 6, 0);
                top.Controls.Add(b);
            }
            info.Text = "正在读取作者主页。如需登录或验证，请在下方完成后点重新载入。";
            Controls.Add(view);
            Controls.Add(top);
            done.Click += delegate { Close(); };
            pause.Click += delegate { SetPause(!paused, "已暂停。可手动浏览，或点击继续滚动。"); };
            refresh.Click += delegate {
                if (view.CoreWebView2 == null) return;
                StartPass();
                SetPause(false, "");
                view.CoreWebView2.Navigate(author == "" ? start : "https://www.douyin.com/user/" + author);
            };
            timer.Tick += Tick;
            Shown += Open;
            FormClosing += delegate { closing = true; timer.Stop(); };
            FormClosed += delegate { timer.Dispose(); };
        }

        // Keep previously collected albums in the owner window, but never mix
        // pagination status or outstanding reads from different page loads.
        void StartPass()
        {
            ++generation;
            received.Clear();
            failed.Clear();
            pending = sequence = latest = 0;
            scrolling = any = end = false;
            last = DateTime.UtcNow;
        }

        async void Open(object sender, EventArgs args)
        {
            try {
                await view.EnsureCoreWebView2Async(await Program.EnvironmentFor("Douyin"));
                if (closing) return;
                var w = view.CoreWebView2;
                w.IsMuted = true;
                w.Settings.IsWebMessageEnabled = false;
                w.Settings.AreHostObjectsAllowed = false;
                w.Settings.IsPasswordAutosaveEnabled = false;
                w.Settings.IsGeneralAutofillEnabled = false;
                w.NewWindowRequested += (s, e) => e.Handled = true;
                w.DownloadStarting += (s, e) => e.Cancel = true;
                w.NavigationStarting += (s,e) => {
                    Uri u;
                    if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out u) || !Links.Allowed(u)) { e.Cancel = true; return; }
                    string found = Links.Author(u);
                    if (found != "" && author != "" && author != found) { e.Cancel = true; return; }
                    if (found != "") author = found;
                    if (navigation != e.NavigationId) {
                        navigation = e.NavigationId;
                        StartPass();
                    }
                };
                w.SourceChanged += delegate {
                    Uri u;
                    if (closing || !Uri.TryCreate(w.Source, UriKind.Absolute, out u)) return;
                    string found = Links.Author(u);
                    if (found == "") return;
                    if (author == "") author = found;
                    if (author == found && (u.Host != "www.douyin.com" || u.AbsolutePath.StartsWith("/share/")))
                        BeginInvoke(new Action(delegate { if (!closing) w.Navigate("https://www.douyin.com/user/" + author); }));
                };
                w.WebResourceResponseReceived += Observe;
                w.NavigationCompleted += (s, e) => {
                    if (closing || navigation != e.NavigationId ||
                        e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                    if (!e.IsSuccess) SetPause(true, "页面未加载成功，请检查网络并点重新载入。");
                    last = DateTime.UtcNow;
                };
                w.Navigate(start);
                timer.Start();
            }
            catch (Exception) { if (!closing) SetPause(true, "浏览器启动失败，请检查 Edge WebView2 运行时，关闭窗口后重试。"); }
        }

        void SetPause(bool value, string reason)
        {
            paused = value;
            pause.Text = value ? "继续滚动" : "暂停滚动";
            if (!value) last = DateTime.UtcNow;
            info.Text = value ? reason : "正在读取  ·  " + counts();
        }

        void FailedPage(string cursor, string message)
        {
            // A transient error followed by a valid retry for this cursor is recoverable.
            if (!received.Contains(cursor)) failed.Add(cursor);
            if (!paused) info.Text = message + "。请检查网页提示，登录或验证后点重新载入。";
        }

        static AlbumPage ReadPage(Stream stream, string expected)
        {
            // WebView2 response streams may be non-seekable and block while
            // waiting for bytes. Read with a bound on a worker thread.
            using (var reader = new StreamReader(stream, Encoding.UTF8)) {
                var buffer = new char[16384];
                var json = new StringBuilder();
                int n;
                while ((n = reader.Read(buffer, 0, buffer.Length)) > 0) {
                    if (json.Length + n > 32 * 1024 * 1024) return null;
                    json.Append(buffer, 0, n);
                }
                return AlbumParser.Parse(json.ToString(), expected);
            }
        }

        async void Observe(object sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            if (closing) return;
            Uri u;
            if (e.Request.Method != "GET" || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out u) ||
                !Links.Posts(u, author)) return;
            var query = HttpUtility.ParseQueryString(u.Query);
            string cursor = query["max_cursor"] ?? query["maxCursor"] ?? query["cursor"];
            if (String.IsNullOrEmpty(cursor)) cursor = "0";
            int pass = generation, order = ++sequence;
            string expected = author;
            ++pending;
            try {
                if (e.Response.StatusCode != 200) {
                    FailedPage(cursor, "作品请求失败（HTTP " + e.Response.StatusCode + "）");
                    return;
                }
                var stream = await e.Response.GetContentAsync();
                if (closing || generation != pass) { if (stream != null) stream.Dispose(); return; }
                if (stream == null) { FailedPage(cursor, "网页没有返回作品内容"); return; }
                var page = await Task.Run(() => ReadPage(stream, expected));
                if (closing || generation != pass) return;
                if (page == null) { FailedPage(cursor, "作品数据过大"); return; }
                bool hasItems = page.albums.Count + page.videos + page.missing.Count > 0;
                if (!hasItems && (page.hasMore != false || cursor == "0")) {
                    FailedPage(cursor, "暂未读到可见作品");
                    return;
                }
                consume(page);
                any |= hasItems;
                failed.Remove(cursor);
                if (received.Add(cursor)) last = DateTime.UtcNow;
                if (order > latest) {
                    latest = order;
                    end = page.hasMore == false;
                }
                if (!paused) info.Text = "正在读取  ·  " + counts() + "     如需登录，请在下方网页操作";
            }
            catch (Exception) { if (!closing && generation == pass) FailedPage(cursor, "读取作品失败"); }
            finally { if (generation == pass) --pending; }
        }

        async void Tick(object sender, EventArgs args)
        {
            if (closing || paused) return;
            double idle = (DateTime.UtcNow - last).TotalSeconds;
            if (idle > 32) {
                SetPause(true, pending > 0 || scrolling ? "等待网页响应超时。请重新载入，或结束读取保留已有结果。" :
                    any ? "没有读到新作品。可手动向下滚动、继续滚动或结束读取。" :
                    "还没读到作品。请确认链接是作者主页，登录后点重新载入。");
                return;
            }
            if (scrolling || pending > 0) return;
            if (idle < 1.4 || string.IsNullOrEmpty(author) || view.Source == null || Links.Author(view.Source) != author) return;
            bool terminal = end;
            if (terminal && idle < 3) return;
            int pass = generation;
            scrolling = true;
            try {
                // The last check only looks for blocking dialogs. Don't close
                // while a login or verification step could change visibility.
                var state = await view.ExecuteScriptAsync(scroll + (terminal ? "(true)" : "(false)"));
                if (closing || generation != pass || paused) return;
                if (state == "\"verify\"") {
                    if (end) { end = false; received.Remove("0"); }
                    SetPause(true, "请在下方完成登录或验证，再点重新载入。");
                }
                else if (terminal && end && pending == 0 && state == "\"ready\"") {
                    if (Completed) Close();
                    else SetPause(true, "已到末页，但可能漏读部分作品。请重新载入，或结束读取保留已有结果。");
                }
            }
            catch (Exception) { /* Navigation can replace the page during a tick. */ }
            finally { if (generation == pass) scrolling = false; }
        }
    }
}
