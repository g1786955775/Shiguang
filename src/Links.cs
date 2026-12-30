using System;
using System.Text.RegularExpressions;
using System.Web;

namespace Shiguang
{
    // Only navigate to a profile or to a Douyin share redirect. Drop all tracking parameters.
    internal static class Links
    {
        static readonly Regex Link = new Regex(@"https?://[^\s<>""'，。、；！？”）【】]+", RegexOptions.IgnoreCase);
        static readonly Regex Profile = new Regex(@"^/(?:share/)?user/([a-zA-Z0-9_-]{3,256}={0,2})/?$");
        static readonly Regex Short = new Regex(@"^/[a-zA-Z0-9_-]{3,96}/?$");

        public static bool Allowed(Uri u)
        {
            if (u == null || !u.IsAbsoluteUri || u.Scheme != "https" || !u.IsDefaultPort || u.UserInfo.Length != 0) return false;
            var host = u.IdnHost.ToLowerInvariant();
            return host == "douyin.com" || host.EndsWith(".douyin.com", StringComparison.Ordinal) ||
                host == "iesdouyin.com" || host.EndsWith(".iesdouyin.com", StringComparison.Ordinal);
        }

        public static string Author(Uri u)
        {
            if (!Allowed(u)) return "";
            Match m = Profile.Match(u.AbsolutePath);
            return m.Success && m.Groups[1].Value != "self" ? m.Groups[1].Value : "";
        }

        public static string Read(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 8192) return "";
            text = text.Trim();
            if (text.StartsWith("www.douyin.com/") || text.StartsWith("v.douyin.com/")) text = "https://" + text;
            foreach (Match m in Link.Matches(text))
            {
                Uri u;
                if (!Uri.TryCreate(m.Value.TrimEnd('.', ',', ')', ']'), UriKind.Absolute, out u) || !Allowed(u)) continue;
                string id = Author(u);
                if (id.Length != 0) return "https://www.douyin.com/user/" + id;
                if (u.Host == "v.douyin.com" && Short.IsMatch(u.AbsolutePath)) return "https://v.douyin.com" + u.AbsolutePath;
            }
            return "";
        }

        public static bool Posts(Uri u, string authorId)
        {
            if (!Allowed(u) || string.IsNullOrEmpty(authorId) || u.Host != "www.douyin.com") return false;
            string path = u.AbsolutePath.TrimEnd('/');
            if (path != "/aweme/v1/web/aweme/post" && path != "/aweme/v1/web/aweme/post/list") return false;
            var q = HttpUtility.ParseQueryString(u.Query);
            string id = q["sec_user_id"] ?? q["sec_uid"];
            return !string.IsNullOrEmpty(id) && id == authorId;
        }
    }
}
