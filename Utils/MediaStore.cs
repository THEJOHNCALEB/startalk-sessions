using Microsoft.AspNetCore.Hosting;

namespace StarTalkSessions.Utils
{
    public static class MediaStore
    {
        public const long MaxImageBytes = CloudinaryMedia.MaxImageBytes;
        public const long MaxVideoBytes = CloudinaryMedia.MaxVideoBytes;

        public static bool IsImage(string extension) => CloudinaryMedia.IsImage(extension);
        public static bool IsVideo(string extension) => CloudinaryMedia.IsVideo(extension);

        public static string? Save(IFormFile file, IWebHostEnvironment env) => CloudinaryMedia.Upload(file);

        public static bool Delete(string? url, IWebHostEnvironment env) => CloudinaryMedia.Delete(url);

        public static List<MediaItem> List(IWebHostEnvironment env, int take = 200) => CloudinaryMedia.List(take);
    }

    public class MediaItem
    {
        public string Url { get; set; } = "";
        public string Name { get; set; } = "";
        public long Size { get; set; }
        public DateTime Modified { get; set; }
        public bool IsVideo => Url.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
            || Url.EndsWith(".webm", StringComparison.OrdinalIgnoreCase)
            || Url.EndsWith(".mov", StringComparison.OrdinalIgnoreCase)
            || Url.EndsWith(".m4v", StringComparison.OrdinalIgnoreCase);
    }
}
