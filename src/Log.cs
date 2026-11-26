using System;
using System.IO;
using System.Text;

namespace NowPlaying
{
    internal static class Log
    {
        private static readonly object Sync = new object();

        public static string DirectoryPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NowPlaying"); }
        }

        public static string FilePath
        {
            get { return Path.Combine(DirectoryPath, "nowplaying.log"); }
        }

        public static void Write(string message)
        {
            Write(message, null);
        }

        public static void Write(string message, Exception exception)
        {
            try
            {
                lock (Sync)
                {
                    Directory.CreateDirectory(DirectoryPath);
                    var builder = new StringBuilder();
                    builder.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    builder.Append("  ");
                    builder.Append(message);
                    if (exception != null)
                    {
                        builder.AppendLine();
                        builder.Append(exception);
                    }
                    builder.AppendLine();
                    File.AppendAllText(FilePath, builder.ToString(), Encoding.UTF8);

                    var info = new FileInfo(FilePath);
                    if (info.Length > 512 * 1024)
                    {
                        string oldPath = FilePath + ".old";
                        try
                        {
                            if (File.Exists(oldPath)) File.Delete(oldPath);
                            File.Move(FilePath, oldPath);
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
                // Logging must never take the app down.
            }
        }
    }
}
