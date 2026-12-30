using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Shiguang
{
    internal static class Archive
    {
        const int MaxBytes = 64 * 1024 * 1024;
        const int Workers = 2;
        const string Manifest = "拾光清单.txt";
        const string Heading = "拾光 · 图集清单";
        const string BatchHeading = "拾光 · 本次保存清单";
        static readonly string[] Domains = {
            "douyinpic.com", "douyincdn.com", "douyin.com", "byteimg.com", "bytecdn.cn",
            "bytedance.com", "amemv.com", "douyinstatic.com", "bytedance.net", "ibytedtos.com"
        };
        static readonly string[] Formats = { ".jpg", ".png", ".webp", ".avif", ".gif", ".heic" };

        public static bool IsMediaUrl(string url)
        {
            Uri uri;
            if (String.IsNullOrWhiteSpace(url) || url.Length > 16384 ||
                url.IndexOfAny(new[] { '\\', '\r', '\n', '\t', ' ' }) >= 0 ||
                !Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != "https" ||
                !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.HostNameType != UriHostNameType.Dns)
                return false;
            string host = uri.Host.ToLowerInvariant();
            return Domains.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal));
        }

        public static Task RunAsync(string root, List<Album> albums, CancellationToken cancel,
                                    Action<string, int, string> report, bool flat = false, bool? manifest = null)
        {
            return RunAsync(root, albums, cancel, report, new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
            }, flat, manifest);
        }

        // The overload accepts an offline HTTP fixture so the real pipeline can run in tests.
        internal static Task RunAsync(string root, List<Album> albums, CancellationToken cancel,
                                       Action<string, int, string> report, HttpMessageHandler handler, bool flat = false, bool? manifest = null)
        {
            return Task.Run(async delegate {
                using (var client = new HttpClient(handler)) {
                    cancel.ThrowIfCancellationRequested();
                    client.DefaultRequestHeaders.Referrer = new Uri("https://www.douyin.com/");
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Shiguang/1.0");
                    string destination = Directory.CreateDirectory(Path.GetFullPath(root)).FullName;
                    var folders = flat ? null : new FolderIndex(destination);
                    bool includeList = manifest ?? !flat;
                    StringBuilder batch = null;
                    try {
                        foreach (Album album in albums) {
                            cancel.ThrowIfCancellationRequested();
                            string id = album.id ?? "";
                            if (!Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{1,48}\z")) throw new IOException("作品编号格式无效。");
                            string path = flat ? destination : folders.For(album);
                            string prefix = flat ? id + "_" : "";
                            // Leave room for the longest temporary suffix on legacy Windows paths.
                            if (flat && path.Length + prefix.Length + 1 + Math.Max(3, album.images.Count.ToString(CultureInfo.InvariantCulture).Length) + 18 >= 260)
                                throw new PathTooLongException("保存路径太长，请选择更短的目录。");
                            int count = album.images.Count;
                            string[] names = new string[count];
                            int next = -1;
                            Func<Task> worker = async delegate {
                                int i;
                                while ((i = Interlocked.Increment(ref next)) < count) {
                                    cancel.ThrowIfCancellationRequested();
                                    string stem = Path.Combine(path, prefix + (i + 1).ToString("D3", CultureInfo.InvariantCulture));
                                    string state = "failed";
                                    try {
                                        string file = FindExisting(stem);
                                        if (file != null) state = "skipped";
                                        else {
                                            file = await Download(client, album.images[i], stem, cancel);
                                            if (file != null) state = "saved";
                                        }
                                        names[i] = file == null ? "缺失" : Path.GetFileName(file);
                                    }
                                    catch (IOException) { names[i] = "缺失"; }
                                    catch (UnauthorizedAccessException) { names[i] = "缺失"; }
                                    lock (names) report(album.id, i, state);
                                }
                            };
                            try {
                                await Task.WhenAll(Enumerable.Range(0, Math.Min(count, Workers)).Select(_ => worker()));
                            }
                            finally {
                                if (flat && includeList) {
                                    if (batch == null) batch = new StringBuilder().AppendLine(BatchHeading);
                                    batch.AppendLine();
                                    AppendEntry(batch, album, names);
                                }
                                else if (includeList) {
                                    var body = new StringBuilder().AppendLine(Heading);
                                    AppendEntry(body, album, names);
                                    WriteManifest(path, body, Heading);
                                }
                            }
                        }
                    }
                    finally {
                        // Keep a single report for this run, including a partially saved album.
                        if (batch != null)
                            WriteManifest(destination, batch, BatchHeading);
                    }
                }
            });
        }

        static string FindExisting(string stem)
        {
            foreach (string extra in new[] { "", "-补存" })
                foreach (string ext in Formats) {
                    string path = stem + extra + ext;
                    if (File.Exists(path) && !IsLink(path) && FileType(path) == ext) return path;
                }
            return null;
        }

        static async Task<string> Download(HttpClient client, List<string> urls, string stem, CancellationToken cancel)
        {
            if (urls == null) return null;
            string[] candidates = urls.Where(IsMediaUrl).Distinct().Take(4).ToArray();
            if (candidates.Length == 0) return null;
            // Try alternate CDN URLs first. A final retry also covers a single transient outage.
            for (int i = 0; i <= candidates.Length; ++i) {
                cancel.ThrowIfCancellationRequested();
                if (i > 0) await Task.Delay(i * 350, cancel);
                string tmp = stem + "." + Guid.NewGuid().ToString("N").Substring(0, 12) + ".part";
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
                    deadline.CancelAfter(TimeSpan.FromSeconds(35));
                    try {
                        bool ok = await Receive(client, new Uri(candidates[i % candidates.Length]), tmp, deadline.Token);
                        if (!ok) continue;
                        string ext = FileType(tmp);
                        if (ext == null) continue;
                        cancel.ThrowIfCancellationRequested();
                        string file = stem + ext;
                        // Never silently overwrite an unrelated or damaged local file.
                        if (File.Exists(file)) file = stem + "-补存" + ext;
                        File.Move(tmp, file);
                        return file;
                    }
                    catch (Exception e) {
                        cancel.ThrowIfCancellationRequested();
                        if (!(e is HttpRequestException || e is IOException || e is OperationCanceledException ||
                              e is ObjectDisposedException || e is WebException || e is UriFormatException)) throw;
                    }
                    finally { if (File.Exists(tmp)) File.Delete(tmp); }
                }
            }
            return null;
        }

        static async Task<bool> Receive(HttpClient client, Uri url, string tmp, CancellationToken cancel)
        {
            for (int redirects = 0; redirects <= 2; ++redirects) {
                if (!IsMediaUrl(url.AbsoluteUri)) return false;
                using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel)) {
                    int code = (int)response.StatusCode;
                    if (code >= 300 && code < 400 && response.Headers.Location != null) {
                        url = new Uri(url, response.Headers.Location);
                        continue;
                    }
                    if (code == 429) await Task.Delay(5000, cancel);
                    if (code != 200 || response.Content == null) return false;
                    long? size = response.Content.Headers.ContentLength;
                    if (size > MaxBytes || size == 0) return false;
                    using (var input = await response.Content.ReadAsStreamAsync())
                    using (cancel.Register(input.Dispose))
                    using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true)) {
                        byte[] buffer = new byte[65536];
                        int n;
                        while ((n = await input.ReadAsync(buffer, 0, buffer.Length, cancel)) != 0) {
                            if (output.Length + n > MaxBytes) return false;
                            await output.WriteAsync(buffer, 0, n, cancel);
                        }
                        return !size.HasValue || output.Length == size.Value;
                    }
                }
            }
            return false;
        }

        // Extended WebP has a VP8X header followed by optional metadata and an
        // image or animation. The header alone does not contain any pixels.
        static bool HasWebPImage(BinaryReader reader)
        {
            Stream stream = reader.BaseStream;
            stream.Position = 12;
            bool found = false;
            for (int n = 0; n < 8192 && stream.Position + 8 <= stream.Length; ++n) {
                string kind = Encoding.ASCII.GetString(reader.ReadBytes(4));
                long size = reader.ReadUInt32();
                long next = stream.Position + size + (size & 1);
                if (next > stream.Length) return false;
                if (kind == "VP8 " && size > 10) {
                    stream.Position += 3;
                    found = reader.ReadByte() == 0x9D && reader.ReadByte() == 1 && reader.ReadByte() == 0x2A;
                }
                if (kind == "VP8L" && size > 5) found = reader.ReadByte() == 0x2F;
                if (kind == "ANMF" && size > 24) found = true;
                stream.Position = next;
            }
            return found && stream.Position == stream.Length;
        }

        // Check the payload itself. CDN URLs and Content-Type can both be misleading.
        static string FileType(string file)
        {
            using (var stream = File.OpenRead(file))
            using (var reader = new BinaryReader(stream)) {
                if (stream.Length < 26 || stream.Length > MaxBytes) return null;
                byte[] header = reader.ReadBytes(24);
                string text = Encoding.ASCII.GetString(header);
                if (text.StartsWith("RIFF", StringComparison.Ordinal) && text.Substring(8, 4) == "WEBP") {
                    if (BitConverter.ToUInt32(header, 4) + 8L != stream.Length) return null;
                    return HasWebPImage(reader) ? ".webp" : null;
                }
                if (text.Substring(4, 4) == "ftyp") {
                    string brand = text.Substring(8, 4);
                    string ext = brand == "avif" || brand == "avis" ? ".avif" :
                                 brand == "heic" || brand == "heix" ? ".heic" : null;
                    if (ext == null) return null;
                    stream.Position = 0;
                    bool data = false, metadata = false;
                    for (int n = 0; n < 8192 && stream.Length - stream.Position >= 8; ++n) {
                        long size = (uint)IPAddress.NetworkToHostOrder(reader.ReadInt32());
                        string box = Encoding.ASCII.GetString(reader.ReadBytes(4));
                        if (size < 8 || size - 8 > stream.Length - stream.Position) return null;
                        if (box == "mdat" && size > 8) data = true;
                        if (box == "meta" && size > 8) metadata = true;
                        stream.Position += size - 8;
                    }
                    return data && metadata && stream.Position == stream.Length ? ext : null;
                }
                stream.Seek(-12, SeekOrigin.End);
                byte[] end = reader.ReadBytes(12);
                string format = null;
                if (header[0] == 255 && header[1] == 216 && header[2] == 255 &&
                    end[10] == 255 && end[11] == 217) format = ".jpg";
                if (header[0] == 137 && text.Substring(1, 3) == "PNG" &&
                    Encoding.ASCII.GetString(end, 4, 4) == "IEND") format = ".png";
                if (text.Substring(0, 3) == "GIF" && end[11] == 59) format = ".gif";
                if (format == null) return null;
                stream.Position = 0;
                try {
                    using (Image image = Image.FromStream(stream, false, false))
                        return image.Width > 0 && image.Height > 0 ? format : null;
                }
                catch (ArgumentException) { return null; }
                catch (OutOfMemoryException) { return null; } // GDI+ may signal an invalid image this way.
            }
        }

        static void AppendEntry(StringBuilder body, Album album, string[] names)
        {
            body.AppendLine("作者  " + Plain(album.author));
            body.AppendLine("日期  " + Plain(album.date));
            body.AppendLine("作品  " + Plain(album.id));
            body.AppendLine("文案  " + Plain(album.title));
            body.AppendFormat("已保存 {0} / {1} 张\r\n\r\n", names.Count(n => n != null && n != "缺失"), names.Length);
            for (int i = 0; i < names.Length; i++)
                body.AppendFormat("{0:D3}  {1}\r\n", i + 1, names[i] ?? "未处理");
        }

        static void WriteManifest(string path, StringBuilder body, string expectedHeading)
        {
            string dest = Path.Combine(path, Manifest);
            string tmp = dest + "." + Guid.NewGuid().ToString("N").Substring(0, 10);
            try {
                File.WriteAllText(tmp, body.ToString(), new UTF8Encoding(true));
                if (!File.Exists(dest)) File.Move(tmp, dest);
                else {
                    if (IsLink(dest)) throw new IOException("清单路径指向链接，已停止写入。");
                    using (var reader = File.OpenText(dest))
                        if (reader.ReadLine() != expectedHeading) throw new IOException("发现同名文件，请移走后重试。");
                    File.Replace(tmp, dest, null);
                }
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        static bool IsLink(string path)
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }

        static string Plain(string text)
        {
            string value = Regex.Replace(text ?? "", @"(?i)https?://\S+", "[链接]");
            return Regex.Replace(value, @"[\p{Cc}\u202a-\u202e\u2066-\u2069]+", " ").Trim();
        }

        static string Label(string text, int limit, string fallback)
        {
            string s = Plain(text);
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            if (s.Length > limit) s = s.Substring(0, Char.IsHighSurrogate(s[limit - 1]) ? limit - 1 : limit);
            s = s.Trim(' ', '.');
            if (s.Length == 0) return fallback;
            if (Regex.IsMatch(s, @"(?i)^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)")) s = "_" + s;
            return s;
        }

        // Stable suffixes keep a changed nickname, title or date from duplicating an album.
        sealed class FolderIndex
        {
            readonly string root;
            readonly Dictionary<string, Dictionary<string, string>> posts = new Dictionary<string, Dictionary<string, string>>();
            readonly Dictionary<string, string> owners = new Dictionary<string, string>();

            public FolderIndex(string path)
            {
                root = path;
            }

            public string For(Album album)
            {
                string identity = String.IsNullOrWhiteSpace(album.authorId) ? album.author : album.authorId;
                string hash;
                using (var sha = SHA256.Create())
                    hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity ?? "")), 0, 6).Replace("-", "");
                string id = album.id;
                string owner;
                if (!owners.TryGetValue(hash, out owner)) {
                    string suffix = " [" + hash + "]";
                    owner = Directory.EnumerateDirectories(root, "*" + suffix).FirstOrDefault(p => !IsLink(p));
                    if (owner == null) owner = Create(Path.Combine(root, Label(album.author, 24, "未知作者") + suffix));
                    var existing = new Dictionary<string, string>();
                    foreach (string dir in Directory.EnumerateDirectories(owner)) {
                        var m = Regex.Match(Path.GetFileName(dir), @" \[([a-zA-Z0-9_-]{1,48})\]$");
                        if (m.Success && !IsLink(dir)) existing[m.Groups[1].Value] = dir;
                    }
                    owners[hash] = owner;
                    posts[hash] = existing;
                }
                string folder;
                if (posts[hash].TryGetValue(id, out folder)) return folder;
                string prefix = Label(album.date, 10, "日期未知") + " ";
                string tail = " [" + id + "]";
                int room = 227 - owner.Length - prefix.Length - tail.Length;
                if (room < 3) throw new PathTooLongException("保存路径太长，请选择更短的目录。");
                string title = Label(album.title, Math.Min(room, 40), "图集");
                folder = Create(Path.Combine(owner, prefix + title + tail));
                posts[hash][id] = folder;
                return folder;
            }

            static string Create(string path)
            {
                if (IsLink(Directory.CreateDirectory(path).FullName)) throw new IOException("目标目录指向链接，已停止写入。");
                return path;
            }
        }
    }
}
