using System;

namespace Shiguang
{
    internal static class ParserTests
    {
        private static AlbumPage Read(string fixture, string author = "alice")
        {
            return AlbumParser.Parse(fixture == null ? null : fixture.Replace('\'', '"'), author);
        }

        private static void Check(bool condition, string description)
        {
            if (!condition) throw new Exception("Parser: " + description);
        }

        public static void Run()
        {
            var profile = Read(@"{
                'status_code':0, 'has_more':1, 'aweme_list':[
                    {'aweme_id':7412345678901234567, 'aweme_type':68,
                     'author':{'nickname':'Alice','sec_uid':'alice'},'desc':'Dusk','create_time':1704124800,
                     'video':{'cover':{'url_list':['https://cdn.example/cover']}},
                     'images':[
                        {'url_list':['//cdn.example/1','https://cdn.example/1'],
                         'download_url_list':['https://cdn.example/large?p=1&sig=abc%2B%3D']},
                        {'url_list':['https://cdn.example/1']}
                     ]},
                    {'aweme_id':'102','aweme_type':0,'video':{'cover':{'url_list':['https://cdn.example/poster']}}},
                    {'aweme_id':'102','aweme_type':0},
                    {'aweme_id':'103','author':{'sec_uid':'other'},'images':['https://cdn.example/other']},
                    {'aweme_id':'104','music':{'cover_url':'https://cdn.example/art'}},
                    {'aweme_id':'bad/id','images':['https://cdn.example/other']},null
                ]
            }");
            Check(profile.hasMore == true && profile.authorId == "alice", "profile pagination and owner");
            Check(profile.videos == 1 && profile.videoIds[0] == "102", "video count excludes duplicates");
            Check(profile.albums.Count == 1 && profile.missing.Count == 0, "skip foreign authors and non-albums");
            Album album = profile.albums[0];
            Check(album.id == "7412345678901234567", "preserve integer precision");
            Check(album.author == "Alice" && album.title == "Dusk" && album.date == "2024-01-02", "China local date");
            Check(album.images.Count == 2 && album.images[0].Count == 2, "preserve positions and dedupe mirrors");
            Check(album.images[0][0] == "https://cdn.example/1", "prefer web display variant");
            Check(album.images[0][1] == "https://cdn.example/large?p=1&sig=abc%2B%3D", "retain download fallback and original query");
            Check(album.images[0][0] == album.images[1][0], "same URL at two positions");
            var multiple = Read(@"{'aweme_id':'444','images':[
                {'downloadImage':{'urlList':['https://cdn.example/download']},
                 'displayImage':{'urlList':['https://cdn.example/display']},
                 'originalImage':{'urlList':['https://cdn.example/original']}},
                {'download_url_list':['https://cdn.example/fallback']}] }");
            Check(String.Join(" ", multiple.albums[0].images[0]) ==
                "https://cdn.example/original https://cdn.example/display https://cdn.example/download", "source order");
            Check(multiple.albums[0].images[1][0] == "https://cdn.example/fallback", "download-only post");

            var detail = Read(@"{
                'data':{'awemeDetail':{
                    'awemeId':'201','createTime':'1704124800000','itemTitle':'Detail',
                    'author':{'secUid':'alice','nickName':'Alice'},'images':[],
                    'imagePostInfo':{'imageList':[
                        {'displayImage':{'urlList':['http://cdn.example/low']},
                         'originalImage':{'urlList':['https://cdn.example/full']}},
                        {'downloadImage':{'urlList':['https://cdn.example/2']}}
                    ]}
                }}
            }", "");
            Check(detail.hasMore == null && detail.albums.Count == 1, "nested camelCase detail");
            Album nested = detail.albums[0];
            Check(nested.date == album.date && nested.authorId == "alice" && nested.title == "Detail", "detail metadata");
            Check(nested.images.Count == 2 && nested.images[0][0] == "https://cdn.example/full" &&
                nested.images[0][1] == "https://cdn.example/low", "prefer full images and require HTTPS");

            var partial = Read(@"{
                'data':{'hasMore':false,'awemeList':[
                    {'aweme_id':'301','aweme_type':68,'video':{'cover':'https://cdn.example/cover'}},
                    {'aweme_id':'302','image_post_info':{'images':[
                        {'url_list':['https://cdn.example/ok']},
                        {'url_list':['file:///tmp/x','https://a@cdn.example/no','https://cdn.example:8080/no']},
                        {'url_list':['https://cdn.example/ok2']}
                    ]}},
                    {'aweme_id':'303','image_count':2,'images':[{'url_list':['https://cdn.example/1']}]},
                    {'aweme_id':'304','images':null,'image_post_info':{'images':[{'url_list':['https://cdn.example/ok']}]}},
                    {'aweme_id':'305','aweme_type':68,'author':{'sec_uid':'other'}}
                ]}
            }");
            Check(partial.hasMore == false && partial.videos == 0, "end of page");
            Check(String.Join(",", partial.missing) == "301,302,303", "missing slots require detail");
            Check(partial.albums.Count == 1 && partial.albums[0].id == "304" &&
                partial.albums[0].authorId == "alice", "fallback owner on profile list");

            foreach (string bad in new [] { null, "", "[]", "{", "not JSON", "<html/>",
                "{'status_code':8,'has_more':0,'aweme_list':[]}",
                "{'has_more':0,'unknown':{'aweme_id':'403','images':['https://cdn.example/x']}}" })
            {
                AlbumPage page = Read(bad);
                Check(page.albums.Count == 0 && page.hasMore == null && page.videos == 0, "ignore errors or unrelated data");
            }
        }
    }
}
