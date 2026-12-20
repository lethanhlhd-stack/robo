using System.IO;

namespace TramMa
{
    internal static class RoboAssets
    {
        static readonly string Root = Path.Combine(Path.GetDirectoryName(typeof(RoboAssets).Assembly.Location), "Robo.Data");

        public static string PathFor(string feature, string file)
        {
            return Path.Combine(Root, feature, file);
        }

        public static string Require(string feature, string file)
        {
            string path = PathFor(feature, file);
            if (!File.Exists(path))
                throw new IOException("Thiếu tệp " + file + ". Hãy đặt thư mục Robo.Data cùng nơi với Robo.exe.");
            return path;
        }
    }
}
