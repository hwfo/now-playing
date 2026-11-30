using System;
using System.IO;

namespace NowPlaying.Tests
{
    internal sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(Root(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        private static string Root()
        {
            try
            {
                string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "NowPlaying.Tests");
                Directory.CreateDirectory(root);
                return root;
            }
            catch (UnauthorizedAccessException)
            {
                // Some sandboxes deny writes below the OS temp directory but allow the
                // test output directory, so keep the temporary files next to the tests.
                string root = System.IO.Path.Combine(AppContext.BaseDirectory, "test-temp");
                Directory.CreateDirectory(root);
                return root;
            }
        }

        public string Path { get; }

        public string File(string name)
        {
            return System.IO.Path.Combine(Path, name);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, true);
                }
            }
            catch
            {
            }
        }
    }
}
