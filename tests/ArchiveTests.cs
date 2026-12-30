using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Shiguang
{
    internal static class ArchiveTests
    {
        const string Cdn = "https://p3-sign.douyinpic.com/";

        static void Assert(bool result, string message)
        {
            if (!result) throw new InvalidOperationException("Archive: " + message);
        }

        sealed class Fixture : HttpMessageHandler
        {
            public int calls;
            public TaskCompletionSource<bool> started = new TaskCompletionSource<bool>();

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
            {
                Interlocked.Increment(ref calls);
                Assert(req.RequestUri.Host == "p3-sign.douyinpic.com", "foreign request");
                Assert(!req.Headers.Contains("Cookie"), "cookie leaked");
                string path = req.RequestUri.AbsolutePath;
                if (path == "/wait") {
                    started.TrySetResult(true);
                    await Task.Delay(15000, ct);
                }
                if (path == "/redirect" || path == "/blocked") {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                    redirect.Headers.Location = new Uri(path == "/blocked" ? "https://example.org/out" : Cdn + "jpg");
                    return redirect;
                }
                byte[] bytes;
                using (var stream = new MemoryStream())
                using (var img = new Bitmap(12, 8)) {
                    img.SetPixel(0, 0, Color.Teal);
                    img.Save(stream, path == "/jpg" ? ImageFormat.Jpeg : ImageFormat.Png);
                    bytes = stream.ToArray();
                }
                if (path == "/truncated") Array.Resize(ref bytes, bytes.Length - 1);
                if (path == "/html") bytes = Encoding.UTF8.GetBytes("<html><body>Sign in first.</body></html>");
                if (path == "/webp" || path == "/broken-webp") {
                    bytes = Convert.FromBase64String("UklGRiIAAABXRUJQVlA4IBYAAAAwAQCdASoBAAEADsD+JaQAA3AAAAAA");
                    if (path == "/broken-webp") bytes[23] = 0;
                }
                var payload = new ByteArrayContent(bytes);
                payload.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
                if (path == "/short") payload.Headers.ContentLength = bytes.Length + 1L;
                if (path == "/oversize") payload.Headers.ContentLength = 999999999;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = payload };
            }
        }

        static string[] Save(string root, Album album, Fixture fixture)
        {
            var states = new string[album.images.Count];
            Archive.RunAsync(root, new List<Album> { album }, CancellationToken.None, (id, index, status) => {
                Assert(album.id == id && states[index] == null, "unexpected or duplicate callback");
                states[index] = status;
            }, fixture).GetAwaiter().GetResult();
            Assert(states.All(s => s != null), "missing callback");
            return states;
        }

        static void ManifestModes(string root, List<Album> albums)
        {
            Action<bool, bool> save = (flat, list) => Archive.RunAsync(root, albums, CancellationToken.None,
                (id, index, status) => Assert(status != "failed", "manifest mode save"),
                new Fixture(), flat, list).GetAwaiter().GetResult();
            save(true, true);
            string manifest = Path.Combine(root, "拾光清单.txt");
            string body = File.ReadAllText(manifest);
            Assert(Directory.GetDirectories(root).Length == 0 && Directory.GetFiles(root).Length == 4 &&
                   Directory.GetFiles(root, "*.txt").Single() == manifest, "flat single manifest");
            Assert(new[] { "123_001.png", "123_002.jpg", "456_001.webp" }.All(name =>
                File.Exists(Path.Combine(root, name)) && body.Contains(name)), "flat manifest includes both albums");

            File.SetLastWriteTimeUtc(manifest, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            DateTime stamp = File.GetLastWriteTimeUtc(manifest);
            save(true, false);
            Assert(File.ReadAllText(manifest) == body && File.GetLastWriteTimeUtc(manifest) == stamp, "list disabled");
            save(false, false);
            Assert(Directory.GetFiles(root, "*.txt", SearchOption.AllDirectories).Single() == manifest &&
                   Directory.GetFiles(root, "001.*", SearchOption.AllDirectories).Length == 2, "grouped without lists");

            File.WriteAllText(manifest, "my notes");
            try { save(true, true); }
            catch (IOException) { }
            Assert(File.ReadAllText(manifest) == "my notes", "foreign list overwritten");
        }

        static void FlatMode(string root)
        {
            Directory.CreateDirectory(root);
            var albums = new List<Album> {
                new Album { id = "123", title = "相册", images = new List<List<string>> {
                    new List<string> { Cdn + "png" }, new List<string> { Cdn + "jpg" } } },
                new Album { id = "456", title = "相册", images = new List<List<string>> {
                    new List<string> { Cdn + "webp" } } }
            };
            Action<string> flat = expected => {
                var fixture = new Fixture();
                var seen = new HashSet<string>();
                Archive.RunAsync(root, albums, CancellationToken.None, (id, index, state) => {
                    Assert(state == expected && seen.Add(id + "_" + index), "flat progress");
                }, fixture, true).GetAwaiter().GetResult();
                Assert(seen.SetEquals(new[] { "123_0", "123_1", "456_0" }), "flat slots");
                Assert(fixture.calls == (expected == "saved" ? 3 : 0), "flat requests");
            };
            flat("saved");
            var names = new HashSet<string>(Directory.GetFileSystemEntries(root).Select(Path.GetFileName));
            Assert(names.SetEquals(new[] { "123_001.png", "123_002.jpg", "456_001.webp" }), "flat files only");
            flat("skipped");
            Assert(Save(root, albums[0], new Fixture()).All(s => s == "saved"), "switch to folders");
            Assert(Directory.GetFiles(root, "*.txt", SearchOption.AllDirectories).Length == 1, "folder manifest");
            flat("skipped");
            ManifestModes(Path.Combine(root, "manifest-options"), albums);

            string local = Path.Combine(root, "123_001.png");
            File.WriteAllText(local, "keep");
            Archive.RunAsync(root, albums, CancellationToken.None, (id, i, state) => { },
                             new Fixture(), true).GetAwaiter().GetResult();
            Assert(File.ReadAllText(local) == "keep", "flat collision");
            albums[0].id = @"..\unsafe";
            try {
                Archive.RunAsync(root, albums, CancellationToken.None, (id, i, state) => { },
                                 new Fixture(), true).GetAwaiter().GetResult();
                Assert(false, "flat unsafe post ID");
            }
            catch (IOException) { }
            Assert(!File.Exists(Path.Combine(root, @"..\unsafe_001.png")), "flat traversal");
        }

        public static void Run()
        {
            Assert(Archive.IsMediaUrl(Cdn + "test?q=1") && Archive.IsMediaUrl("https://p0.byteimg.com/p"), "CDN URLs");
            foreach (string url in new[] { null, "file:///test", "http://p3.douyinpic.com/p", "https://example.org/",
                "https://fakedouyinpic.com/", "https://douyinpic.com.example.org/", "https://p.douyinpic.com:80/",
                "https://douyinpic.com@localhost/", "https://evil@p.douyinpic.com/", "https://127.0.0.1/" })
                Assert(!Archive.IsMediaUrl(url), "unsafe URL");

            string root = Path.Combine(Path.GetTempPath(), "sg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                var album = new Album {
                    id = "7612345678901234567", date = "2026-12-30", authorId = "test-account",
                    author = "CON.txt<>*/|\r\n", title = @"..\..\相册/测试 https://example.org/?private-key",
                    images = new List<List<string>> {
                        new List<string> { Cdn + "png?private-key" },
                        new List<string> { Cdn + "redirect" },
                        new List<string> { Cdn + "webp" },
                        new List<string> { Cdn + "blocked", Cdn + "broken-webp", Cdn + "png" },
                        new List<string> { Cdn + "html" },
                        new List<string> { Cdn + "truncated" },
                        new List<string> { Cdn + "short" },
                        new List<string> { Cdn + "oversize" },
                        new List<string> { "https://example.org/bad" }
                    }
                };
                var states = Save(root, album, new Fixture());
                Assert(states.Take(4).All(s => s == "saved") && states.Skip(4).All(s => s == "failed"), "media validation");
                string folder = Directory.GetDirectories(Directory.GetDirectories(root).Single()).Single();
                string manifest = Directory.GetFiles(folder, "*.txt").Single();
                Assert(!folder.Contains("private-key") && !File.ReadAllText(manifest).Contains("private-key"), "private data");
                Assert(File.ReadAllText(manifest).Contains("005  缺失"), "missing slot");
                Assert(File.Exists(Path.Combine(folder, "001.png")) && File.Exists(Path.Combine(folder, "002.jpg")) &&
                       File.Exists(Path.Combine(folder, "003.webp")), "format detection");
                Assert(Directory.GetFiles(folder, "*.part").Length == 0, "temporary files remain");

                album.title = "changed";
                album.author = "changed";
                album.date = "";
                for (int i = 4; i < album.images.Count; i++) album.images[i] = new List<string> { Cdn + "png" };
                var retry = new Fixture();
                states = Save(root, album, retry);
                Assert(states.Take(4).All(s => s == "skipped") && states.Skip(4).All(s => s == "saved"), "resume");
                Assert(retry.calls == 5 && File.ReadAllText(manifest).Contains("9 / 9"), "resume requests and manifest");
                string bad = Path.Combine(folder, "004.png");
                File.WriteAllText(bad, "keep");
                album.images[3] = new List<string> { Cdn + "png" };
                retry = new Fixture();
                states = Save(root, album, retry);
                Assert(states[3] == "saved" && retry.calls == 1 && File.ReadAllText(bad) == "keep", "damaged file");
                Assert(Save(root, album, new Fixture()).All(s => s == "skipped"), "repeat after repair");

                File.WriteAllText(manifest, "local notes");
                try {
                    Save(root, album, new Fixture());
                    Assert(false, "overwrote local notes");
                }
                catch (IOException) { Assert(File.ReadAllText(manifest) == "local notes", "manifest conflict"); }

                album.id = @"..\unsafe";
                try {
                    Save(root, album, new Fixture());
                    Assert(false, "accepted unsafe post ID");
                }
                catch (IOException) { }

                album.id = "7612345678901234568";
                album.authorId = album.author = album.date = album.title = "";
                album.images = new List<List<string>> { new List<string> { Cdn + "wait" } };
                using (var cancel = new CancellationTokenSource()) {
                    var slow = new Fixture();
                    Task pending = Archive.RunAsync(root, new List<Album> { album }, cancel.Token,
                        (id, i, s) => Assert(false, "unexpected progress on cancellation"), slow);
                    Assert(slow.started.Task.Wait(4000), "request did not start");
                    cancel.Cancel();
                    try {
                        pending.GetAwaiter().GetResult();
                        Assert(false, "expected cancellation");
                    }
                    catch (OperationCanceledException) { }
                    Assert(Directory.GetFiles(root, "*.part", SearchOption.AllDirectories).Length == 0, "cancel cleanup");
                }
                FlatMode(Path.Combine(root, "flat"));
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
