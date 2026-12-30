using System;

namespace Shiguang
{
    internal static class RunTests
    {
        [STAThread]
        private static int Main()
        {
            try
            {
                ArchiveTests.Run();
                Console.WriteLine("PASS ArchiveTests");
                ParserTests.Run();
                Console.WriteLine("PASS ParserTests");
                LinkTests.Run();
                Console.WriteLine("PASS LinkTests");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}
