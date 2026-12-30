using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: AssemblyTitle("拾光 · 抖音图文归档")]
[assembly: AssemblyProduct("Shiguang")]
[assembly: AssemblyVersion("0.1.2.0")]
[assembly: AssemblyInformationalVersion("0.1.2-preview")]

namespace Shiguang
{
    internal static class Program
    {
        public static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shiguang");
        public static Task<CoreWebView2Environment> EnvironmentFor(string name)
        {
            return CoreWebView2Environment.CreateAsync(null, Path.Combine(Data, name));
        }

        public static string Resource(string filename)
        {
            using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(filename), Encoding.UTF8))
                return r.ReadToEnd();
        }

        [STAThread]
        public static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // The legacy .NET Framework HTTP stack can lose the connection on some
            // image CDN endpoints when negotiating with the system default.
            System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
            bool first;
            using (var mutex = new Mutex(true, "Local\\Shiguang.Album.577524a3", out first)) {
                if (!first) { MessageBox.Show("拾光已在运行，请切换到已打开的窗口。", "拾光"); return; }
                Application.Run(new MainWindow());
            }
        }
    }

    internal sealed class MainWindow : Form
    {
        const string Home = "https://shiguang.invalid/";
        readonly WebView2 ui = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(248, 249, 246) };
        readonly Dictionary<string, Album> albums = new Dictionary<string, Album>();
        readonly HashSet<string> videos = new HashSet<string>();
        readonly HashSet<string> missing = new HashSet<string>();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
        readonly string preference = Path.Combine(Program.Data, "folder-preview.txt");
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "拾光-展示图");
        Reader reader;
        CancellationTokenSource saving;
        bool closeWhenDone;

        public MainWindow()
        {
            Text = "拾光  ·  抖音图文归档  ·  v0.1.2 测试版";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            MinimumSize = new Size(760, 540);
            ClientSize = new Size(1130, 772);
            Controls.Add(ui);
            Shown += Boot;
            FormClosing += (s, e) => {
                if (saving != null) { e.Cancel = true; closeWhenDone = true; saving.Cancel(); }
            };
        }

        async void Boot(object sender, EventArgs args)
        {
            try {
                if (File.Exists(preference)) {
                    string saved = File.ReadAllText(preference).Trim();
                    if (Path.IsPathRooted(saved) && !saved.StartsWith(@"\\") && Directory.Exists(saved)) folder = saved;
                }
            } catch (Exception) { /* The default folder is always available for selection. */ }
            try {
                var bounds = Screen.FromControl(this).WorkingArea;
                if (Height > bounds.Height || Width > bounds.Width) WindowState = FormWindowState.Maximized;
                var env = await Program.EnvironmentFor("Shell");
                await ui.EnsureCoreWebView2Async(env);
                var w = ui.CoreWebView2;
                w.Settings.AreDefaultContextMenusEnabled = false;
                w.Settings.AreBrowserAcceleratorKeysEnabled = false;
                w.Settings.AreHostObjectsAllowed = false;
                w.Settings.IsZoomControlEnabled = false;
                w.Settings.IsStatusBarEnabled = false;
                w.NavigationStarting += (s, e) => e.Cancel = e.Uri != Home;
                w.NewWindowRequested += (s, e) => e.Handled = true;
                w.DownloadStarting += (s, e) => e.Cancel = true;
                w.AddWebResourceRequestedFilter(Home + "*", CoreWebView2WebResourceContext.All);
                w.WebResourceRequested += (s,e) => {
                    string name = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
                    string mime;
                    if (name == "dragon.webp") {
                        var portrait = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
                        e.Response = env.CreateWebResourceResponse(portrait, 200, "OK", "Content-Type: image/webp\r\nCache-Control: no-store");
                        return;
                    }
                    switch (name) {
                        case "": name = "index.html"; mime = "text/html"; break;
                        case "app.js": mime = "text/javascript"; break;
                        case "app.css": mime = "text/css"; break;
                        case "prints.svg": mime = "image/svg+xml"; break;
                        default: e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", ""); return;
                    }
                    var data = new MemoryStream(Encoding.UTF8.GetBytes(Program.Resource(name)));
                    e.Response = env.CreateWebResourceResponse(data, 200, "OK", "Content-Type: " + mime +
                        "; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer");
                };
                w.WebMessageReceived += (s, e) => {
                    if (e.Source != Home || e.WebMessageAsJson.Length > 4 * 1024 * 1024) return;
                    string msg = e.WebMessageAsJson;
                    // Defer native dialogs until the WebView event has returned.
                    BeginInvoke(new Action(() => Dispatch(msg)));
                };
                w.Navigate(Home);
            }
            catch (Exception ex) {
                if (IsDisposed) return;
                MessageBox.Show("窗口启动失败，请完整解压安装包并确认已安装 Microsoft Edge WebView2 运行时。\n" + ex.GetType().Name, "拾光");
                Close();
            }
        }

        void Send(object obj)
        {
            if (!IsDisposed && !Disposing && ui.CoreWebView2 != null)
                ui.CoreWebView2.PostWebMessageAsJson(json.Serialize(obj));
        }
        void Notice(string text) { Send(new { kind = "notice", text }); }
        void Folder() { Send(new { kind = "folder", path = folder }); }

        sealed class Command
        {
            public string action { get; set; }
            public string value { get; set; }
            public List<string> ids { get; set; }
            public bool flat { get; set; }
            public bool? manifest { get; set; }
        }

        void Dispatch(string message)
        {
            try {
                var c = json.Deserialize<Command>(message);
                if (c == null) return;
                switch (c.action) {
                    case "init": Folder(); break;
                    case "paste":
                        Send(new { kind = "paste", text = Clipboard.ContainsText() ? Clipboard.GetText() : "" });
                        break;
                    case "scan":
                        if (saving == null && reader == null) Scan(c.value);
                        break;
                    case "reader":
                        if (reader != null) { reader.WindowState = FormWindowState.Normal; reader.Activate(); }
                        break;
                    case "stop":
                        if (reader != null) reader.Close();
                        if (saving != null) saving.Cancel();
                        break;
                    case "choose":
                        if (saving != null) break;
                        using (var picker = new FolderBrowserDialog { Description = "选择保存图片的文件夹", SelectedPath = folder }) {
                            if (picker.ShowDialog(this) == DialogResult.OK) {
                                folder = picker.SelectedPath;
                                Folder();
                                try { File.WriteAllText(preference, folder); } catch (IOException) { Notice("仅本次使用此目录。"); }
                            }
                        }
                        break;
                    case "open":
                        Directory.CreateDirectory(folder);
                        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = false });
                        break;
                    case "save":
                        if (reader == null && saving == null && c.ids != null)
                            Save(c.ids.Distinct().Where(id => id != null && albums.ContainsKey(id)).Select(id => albums[id]).ToList(), c.flat, c.manifest);
                        break;
                    case "clearLogin":
                        if (reader == null && saving == null) ClearLogin();
                        break;
                }
            }
            catch (Exception) { Notice("操作未完成，请检查目录权限、剪贴板或浏览器运行状态。"); }
        }

        async void ClearLogin()
        {
            try {
                using (var hidden = new WebView2 { Visible = false }) {
                    Controls.Add(hidden);
                    await hidden.EnsureCoreWebView2Async(await Program.EnvironmentFor("Douyin"));
                    await hidden.CoreWebView2.Profile.ClearBrowsingDataAsync();
                    Controls.Remove(hidden);
                }
                Notice("已清除拾光内的抖音登录和网页缓存。");
            }
            catch (Exception) { Notice("无法清除登录，请重启拾光后再试。"); }
        }

        string Counts() { return string.Format("{0} 篇图文   /   {1} 张图片   /   跳过 {2} 条视频", albums.Count, albums.Values.Sum(a => a.images.Count), videos.Count); }

        void Scan(string input)
        {
            string url = Links.Read(input);
            if (url == "") { Notice("请粘贴抖音作者主页链接，或包含主页短链接的分享文字。"); return; }
            albums.Clear(); missing.Clear(); videos.Clear();
            Send(new { kind = "start", url });
            reader = new Reader(url, AddPage, Counts);
            reader.FormClosed += delegate {
                bool complete = reader.Completed;
                reader = null;
                Send(new { kind = "finish", complete, missing = missing.ToArray(), videos = videos.Count });
                Activate();
            };
            reader.Show(this);
        }

        void AddPage(AlbumPage page)
        {
            videos.UnionWith(page.videoIds);
            missing.UnionWith(page.missing);
            var items = new List<object>();
            foreach (var a in page.albums) {
                if (a.images.Any(p => !p.Any(Archive.IsMediaUrl))) { missing.Add(a.id); continue; }
                albums[a.id] = a;
                string thumb = a.images[0].First(Archive.IsMediaUrl);
                items.Add(new { a.id, a.author, a.title, a.date, count = a.images.Count, thumb });
            }
            missing.ExceptWith(albums.Keys);
            Send(new { kind = "items", items, videos = videos.Count, missing = missing.ToArray() });
        }

        async void Save(List<Album> list, bool flat, bool? manifest)
        {
            if (list.Count == 0) { Notice("请先选择图集。"); return; }
            saving = new CancellationTokenSource();
            int saved = 0, skipped = 0, failed = 0;
            string error = "";
            int total = list.Sum(a => a.images.Count);
            Send(new { kind = "beginSave", total });
            try {
                await Archive.RunAsync(folder, list, saving.Token, (id, index, state) => {
                    if (state == "saved") ++saved;
                    else if (state == "skipped") ++skipped;
                    else ++failed;
                    var result = new { kind = "progress", id, index, state, saved, skipped, failed };
                    BeginInvoke(new Action(() => Send(result)));
                }, flat, manifest);
            }
            catch (OperationCanceledException) { }
            catch (PathTooLongException) { error = "路径太长，请选择较短的保存目录。"; }
            catch (IOException) { error = "文件写入受阻，请检查磁盘空间及同名清单，也可以关闭「生成清单」重试。"; }
            catch (Exception) { error = "保存中断，请检查磁盘空间和目录写入权限。"; }
            finally {
                bool cancelled = saving.IsCancellationRequested;
                saving.Dispose();
                saving = null;
                Send(new { kind = "done", cancelled, saved, skipped, failed, error });
                if (closeWhenDone) Close();
            }
        }
    }
}
