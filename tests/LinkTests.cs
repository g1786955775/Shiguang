using System;

namespace Shiguang
{
    internal static class LinkTests
    {
        static void Check(bool ok) { if (!ok) throw new Exception("URL filter failed"); }
        public static void Run()
        {
            const string target = "https://www.douyin.com/user/MS_Foo-000";
            Check(Links.Read("复制链接 " + target + "?modal_id=123&x=abc") == target);
            Check(Links.Read("https://www.iesdouyin.com/share/user/MS_Foo-000/") == target);
            Check(Links.Read("主页 https://v.douyin.com/xx-yy_z/，打开看看") == "https://v.douyin.com/xx-yy_z/");
            foreach(string bad in new [] { "file:///data", "https://douyin.com.example.net/user/123456",
                "https://www.douyin.com:880/user/MS_1234", "https://www.douyin.com/note/12345",
                "https://evil.com@www.douyin.com/user/MS_test", "https://www.douyin.com/user/self" })
                Check(Links.Read(bad) == "");
            string req = "https://www.douyin.com/aweme/v1/web/aweme/post/?sec_user_id=abc";
            Check(Links.Posts(new Uri(req), "abc"));
            Check(!Links.Posts(new Uri(req), "xyz"));
            Check(!Links.Posts(new Uri(req.Replace("/post/", "/favorite/")), "abc"));
        }
    }
}
