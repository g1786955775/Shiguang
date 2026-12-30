using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Shiguang
{
    internal sealed class Album
    {
        public string id, authorId, author, date, title;
        public List<List<string>> images = new List<List<string>>();
    }

    internal sealed class AlbumPage
    {
        public List<Album> albums = new List<Album>();
        public List<string> videoIds = new List<string>();
        public List<string> missing = new List<string>();
        public int videos;
        public bool? hasMore;
        public string authorId = "";
    }

    // Read only the requested post envelopes. Never search arbitrary nested objects:
    // a response may also contain recommended posts, avatars, posters and music.
    internal static class AlbumParser
    {
        public static AlbumPage Parse(string json, string expectedAuthorId)
        {
            var page = new AlbumPage();
            if (String.IsNullOrWhiteSpace(json) || json.Length > 32 * 1024 * 1024)
                return page;

            Map root;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = json.Length, RecursionLimit = 128 };
                root = serializer.DeserializeObject(json) as Map;
            }
            catch (ArgumentException) { return page; }
            catch (InvalidOperationException) { return page; }
            catch (FormatException) { return page; }
            catch (OverflowException) { return page; }
            if (root == null || Failed(root)) return page;

            Map data = Get(root, "data") as Map ?? root;
            if (Failed(data)) return page;
            var posts = Get(data, "aweme_list", "awemeList", "item_list", "itemList") as IList;
            if (posts != null)
            {
                string more = Text(data, "has_more", "hasMore");
                if (more == "") more = Text(root, "has_more", "hasMore");
                if (more == "1" || more == "True" || more == "true") page.hasMore = true;
                if (more == "0" || more == "False" || more == "false") page.hasMore = false;
            }
            else
            {
                var detail = Get(data, "aweme_detail", "awemeDetail", "item_detail", "itemDetail") as Map;
                posts = new object[] { detail ?? data };
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (object raw in posts)
            {
                var item = raw as Map;
                string id = Text(item, "aweme_id", "awemeId", "item_id", "itemId", "id");
                if (!ValidId(id)) continue;
                Map user = Get(item, "author", "authorInfo") as Map;
                string sec = Text(user, "sec_uid", "secUid");
                if (sec == "") sec = Text(item, "author_sec_uid", "authorSecUid", "sec_uid", "secUid");
                string target = String.IsNullOrEmpty(expectedAuthorId) ? page.authorId : expectedAuthorId;
                if (sec != "" && target != "" && sec != target) continue;
                if (!seen.Add(id)) continue;
                if (sec != "") page.authorId = sec;

                var info = Get(item, "image_post_info", "imagePostInfo", "image_post", "imagePost") as Map;
                var photos = PhotoList(item);
                var nested = PhotoList(info);
                if (nested != null && (photos == null || nested.Count > photos.Count)) photos = nested;
                int count = photos == null ? 0 : photos.Count;
                int advertised = Math.Max(PhotoCount(item), PhotoCount(info));
                if (count == 0)
                {
                    string type = Text(item, "aweme_type", "awemeType");
                    if (advertised > 0 || type == "68" || type == "2" || type == "150" ||
                        info != null || Text(item, "is_slides", "isSlides") == "True")
                        page.missing.Add(id);
                    else if (Get(item, "video", "video_id", "videoId") != null || type == "0")
                        page.videoIds.Add(id);
                    continue;
                }

                // Keep the original order, including intentional duplicates. Never
                // renumber a truncated album: its missing slots would break resume.
                var album = new Album {
                    id = id,
                    authorId = sec != "" ? sec : (target != "" ? target : Text(user, "uid", "id")),
                    author = Text(user, "nickname", "nickName", "unique_id", "uniqueId"),
                    title = Text(item, "desc", "item_title", "itemTitle", "title", "preview_title", "previewTitle"),
                    date = PostDate(Text(item, "create_time", "createTime"))
                };
                if (advertised <= count)
                {
                    foreach (object photo in photos)
                    {
                        var options = Candidates(photo);
                        if (options.Count == 0) break;
                        album.images.Add(options);
                    }
                }
                if (album.images.Count == count) page.albums.Add(album);
                else page.missing.Add(id);
            }
            page.videos = page.videoIds.Count;
            return page;
        }

        private static bool ValidId(string id)
        {
            if (id.Length == 0 || id.Length > 32) return false;
            foreach (char c in id) if (c < '0' || c > '9') return false;
            return true;
        }

        private static bool Failed(Map data)
        {
            string status = Text(data, "status_code", "statusCode");
            return status != "" && status != "0";
        }

        private static object Get(Map obj, params string[] keys)
        {
            if (obj == null) return null;
            foreach (string key in keys)
            {
                object value;
                if (!obj.TryGetValue(key, out value) || value == null) continue;
                if (value is string && String.IsNullOrWhiteSpace((string)value)) continue;
                return value;
            }
            return null;
        }

        private static string Text(Map obj, params string[] keys)
        {
            object value = Get(obj, keys);
            if (value == null || value is Map || value is IList) return "";
            return Convert.ToString(value, CultureInfo.InvariantCulture).Trim();
        }

        private static IList PhotoList(Map obj)
        {
            foreach (string key in new [] { "images", "image_list", "imageList" })
            {
                var photos = Get(obj, key) as IList;
                if (photos != null && photos.Count > 0) return photos;
            }
            return null;
        }

        private static int PhotoCount(Map obj)
        {
            int count;
            return Int32.TryParse(Text(obj, "image_count", "imageCount", "images_count", "imagesCount"), out count) ? count : 0;
        }

        private static string PostDate(string value)
        {
            long time;
            if (!Int64.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out time)) return "";
            if (time >= 1000000000000L) time /= 1000;
            if (time <= 0 || time >= 253402272000L) return "";
            return new DateTime(1970, 1, 1, 8, 0, 0).AddSeconds(time).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private static readonly string[] Sources = {
            "original_image", "originalImage", "origin_image", "originImage",
            "original_url_list", "originalUrlList", "origin_url_list", "originUrlList",
            // Web display variants may omit the platform overlay added to download variants.
            "url_list", "urlList", "display_image", "displayImage", "imageURL", "imageUrl", "url",
            "download_image", "downloadImage", "download_url_list", "downloadUrlList"
        };

        private static List<string> Candidates(object photo)
        {
            var result = new List<string>();
            var map = photo as Map;
            if (map == null) AddUrls(result, photo);
            else foreach (string key in Sources)
            {
                object source;
                if (!map.TryGetValue(key, out source)) continue;
                if (source is Map) source = Get((Map)source, "url_list", "urlList", "url");
                AddUrls(result, source);
            }
            return result;
        }

        // Keep signed strings verbatim. Archive additionally checks the host and
        // validates the actual image data before writing any downloaded bytes.
        private static void AddUrls(List<string> urls, object source)
        {
            if (source == null) return;
            foreach (object value in source as IList ?? new object[] { source })
            {
                string url = value as string;
                if (String.IsNullOrWhiteSpace(url)) continue;
                if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;
                if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) url = "https:" + url.Substring(5);
                Uri uri;
                if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps ||
                    uri.UserInfo.Length != 0 || !uri.IsDefaultPort || urls.Contains(url)) continue;
                urls.Add(url);
            }
        }
    }
}
