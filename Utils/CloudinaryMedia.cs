using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using StarTalkSessions.Data;
using System.Globalization;
using System.Net;

namespace StarTalkSessions.Utils
{
    public static class CloudinaryMedia
    {
        public const long MaxImageBytes = 50L * 1024 * 1024;
        public const long MaxVideoBytes = 600L * 1024 * 1024;

        private static readonly HashSet<string> AllowedImages = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".webp", ".gif", ".avif", ".bmp"
        };

        private static readonly HashSet<string> AllowedVideos = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".webm", ".mov", ".m4v"
        };

        private static readonly Lazy<CloudAccount> Account = new(ReadAccount);

        private sealed record CloudAccount(string CloudName, string ApiKey, string ApiSecret);

        public static bool IsConfigured =>
            !string.IsNullOrWhiteSpace(Account.Value.CloudName)
            && !string.IsNullOrWhiteSpace(Account.Value.ApiKey)
            && !string.IsNullOrWhiteSpace(Account.Value.ApiSecret);

        public static string CloudName =>
            string.IsNullOrWhiteSpace(Account.Value.CloudName) ? "demo" : Account.Value.CloudName;

        public static string Folder =>
            FirstNonEmpty(Environment.GetEnvironmentVariable("CLOUDINARY_FOLDER"), "startalk-sessions")!;

        public static string LogoUrl => Url("/images/logo.png");

        public static bool IsImage(string extension) => AllowedImages.Contains(extension);
        public static bool IsVideo(string extension) => AllowedVideos.Contains(extension);

        public static string Url(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return LogoUrl;

            var clean = value.Trim();

            if (clean.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return clean;

            if (clean.StartsWith("//", StringComparison.Ordinal)) return "https:" + clean;

            if (IsCloudinaryUrl(clean)) return NormalizeCloudinaryUrl(clean);

            if (Uri.TryCreate(clean, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return Fetch(clean, IsVideoPath(clean) ? "video" : "image");
            }

            if (clean.StartsWith("/images/logo", StringComparison.OrdinalIgnoreCase)) return LogoUrl;

            return Deliver(clean.TrimStart('/'), IsVideoPath(clean) ? "video" : "image");
        }

        public static string UrlOrEmpty(string? value) =>
            string.IsNullOrWhiteSpace(value) ? "" : Url(value);

        public static string Image(string publicId) => Deliver(publicId, "image");
        public static string Video(string publicId) => Deliver(publicId, "video");

        public static string Fetch(string remoteUrl, string resourceType = "image")
        {
            if (string.IsNullOrWhiteSpace(remoteUrl)) return LogoUrl;
            var escaped = remoteUrl.Trim()
                .Replace("?", "%3F", StringComparison.Ordinal)
                .Replace("&", "%26", StringComparison.Ordinal)
                .Replace("#", "%23", StringComparison.Ordinal)
                .Replace(" ", "%20", StringComparison.Ordinal);
            return $"https://res.cloudinary.com/{CloudName}/{resourceType}/fetch/f_auto,q_auto/{escaped}";
        }

        public static string? Upload(IFormFile? file)
        {
            if (file == null || file.Length <= 0 || !IsConfigured) return null;

            var ext = Path.GetExtension(file.FileName);
            if (string.IsNullOrWhiteSpace(ext) || (!IsImage(ext) && !IsVideo(ext))) return null;

            var isVideo = IsVideo(ext);
            var max = isVideo ? MaxVideoBytes : MaxImageBytes;
            if (file.Length > max) return null;
            if (!file.ContentType.StartsWith("image", StringComparison.OrdinalIgnoreCase)
                && !file.ContentType.StartsWith("video", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                var now = DateTime.UtcNow;
                var publicId = $"{Folder}/{now:yyyy}/{now:MM}/{Guid.NewGuid():N}";
                var client = CreateClient();
                using var stream = file.OpenReadStream();
                var description = new FileDescription(file.FileName, stream);

                UploadResult result;
                if (isVideo)
                {
                    var parameters = new VideoUploadParams { File = description, PublicId = publicId };
                    result = file.Length > 20L * 1024 * 1024
                        ? client.UploadLarge(parameters, 20 * 1024 * 1024)
                        : client.Upload(parameters);
                }
                else
                {
                    result = client.Upload(new ImageUploadParams { File = description, PublicId = publicId });
                }

                if (result == null || result.StatusCode != HttpStatusCode.OK || string.IsNullOrWhiteSpace(result.PublicId))
                {
                    return null;
                }

                return Deliver(result.PublicId, isVideo ? "video" : "image");
            }
            catch
            {
                return null;
            }
        }

        public static bool Delete(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || !IsConfigured) return false;

            var clean = value.Trim();
            if (clean.Contains("/fetch/", StringComparison.OrdinalIgnoreCase)) return false;

            var resourceType = ResourceTypeFromCloudinaryUrl(clean);
            var publicId = PublicIdFromCloudinaryUrl(clean);
            if (string.IsNullOrWhiteSpace(resourceType) || string.IsNullOrWhiteSpace(publicId)) return false;

            try
            {
                var result = CreateClient().Destroy(new DeletionParams(publicId)
                {
                    ResourceType = resourceType == "video"
                        ? global::CloudinaryDotNet.Actions.ResourceType.Video
                        : global::CloudinaryDotNet.Actions.ResourceType.Image,
                    Invalidate = true
                });
                return result?.StatusCode == HttpStatusCode.OK;
            }
            catch
            {
                return false;
            }
        }

        public static List<MediaItem> List(int take = 200)
        {
            var items = new List<MediaItem>();
            if (!IsConfigured) return items;

            try
            {
                var client = CreateClient();
                foreach (var resourceType in new[] { "image", "video" })
                {
                    var result = client.ListResources(new ListResourcesParams
                    {
                        ResourceType = resourceType == "video"
                            ? global::CloudinaryDotNet.Actions.ResourceType.Video
                            : global::CloudinaryDotNet.Actions.ResourceType.Image,
                        Type = "upload",
                        MaxResults = Math.Min(Math.Max(take, 1), 500),
                        Direction = "desc"
                    });

                    foreach (var resource in result.Resources ?? Array.Empty<Resource>())
                    {
                        items.Add(new MediaItem
                        {
                            Url = Deliver(resource.PublicId, resourceType),
                            Name = Path.GetFileName(resource.PublicId),
                            Size = resource.Bytes > 0 ? resource.Bytes : resource.Length,
                            Modified = ParseCreated(resource.CreatedAt)
                        });
                    }
                }
            }
            catch
            {
                return items;
            }

            return items.OrderByDescending(i => i.Modified).Take(take).ToList();
        }

        public static async Task NormalizeDatabaseAsync(IServiceProvider services)
        {
            using var scope = services.CreateScope();
            var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
            var ctl = CancellationToken.None;
            var updated = 0;

            if (!IsConfigured)
            {
                logger.LogWarning("Cloudinary is not configured. Set CLOUDINARY_CLOUD_NAME, CLOUDINARY_API_KEY and CLOUDINARY_API_SECRET.");
                return;
            }

            var categoryDb = scope.ServiceProvider.GetRequiredService<CategoryDatabaseAccess>();
            foreach (var item in await categoryDb.QueryManyAsync(x => true, ctl))
            {
                var next = UrlOrEmpty(item.ImageUrl);
                if (next == item.ImageUrl) continue;
                item.ImageUrl = next;
                if (await categoryDb.UpdateAsync(item, ctl)) updated++;
            }

            var productDb = scope.ServiceProvider.GetRequiredService<ProductDatabaseAccess>();
            foreach (var item in await productDb.QueryManyAsync(x => true, ctl))
            {
                var changed = NormalizeList(item.Images, UrlOrEmpty);
                if (!changed) continue;
                if (await productDb.UpdateAsync(item, ctl)) updated++;
            }

            var projectDb = scope.ServiceProvider.GetRequiredService<ProjectDatabaseAccess>();
            foreach (var item in await projectDb.QueryManyAsync(x => true, ctl))
            {
                var changed = false;
                var cover = UrlOrEmpty(item.CoverImage);
                var before = UrlOrEmpty(item.BeforeImage);
                var after = UrlOrEmpty(item.AfterImage);
                if (cover != item.CoverImage) { item.CoverImage = cover; changed = true; }
                if (before != item.BeforeImage) { item.BeforeImage = before; changed = true; }
                if (after != item.AfterImage) { item.AfterImage = after; changed = true; }
                if (NormalizeList(item.Gallery, UrlOrEmpty)) changed = true;
                if (changed && await projectDb.UpdateAsync(item, ctl)) updated++;
            }

            var blogDb = scope.ServiceProvider.GetRequiredService<BlogDatabaseAccess>();
            foreach (var item in await blogDb.QueryManyAsync(x => true, ctl))
            {
                var next = UrlOrEmpty(item.CoverImage);
                if (next == item.CoverImage) continue;
                item.CoverImage = next;
                if (await blogDb.UpdateAsync(item, ctl)) updated++;
            }

            var adDb = scope.ServiceProvider.GetRequiredService<BannerAdDatabaseAccess>();
            foreach (var item in await adDb.QueryManyAsync(x => true, ctl))
            {
                var next = UrlOrEmpty(item.ImageUrl);
                if (next == item.ImageUrl) continue;
                item.ImageUrl = next;
                if (await adDb.UpdateAsync(item, ctl)) updated++;
            }

            var homeDb = scope.ServiceProvider.GetRequiredService<HomeContentDatabaseAccess>();
            foreach (var item in await homeDb.QueryManyAsync(x => true, ctl))
            {
                var next = UrlOrEmpty(item.ImageUrl);
                if (next == item.ImageUrl) continue;
                item.ImageUrl = next;
                if (await homeDb.UpdateAsync(item, ctl)) updated++;
            }

            var serviceDb = scope.ServiceProvider.GetRequiredService<ServiceDatabaseAccess>();
            foreach (var item in await serviceDb.QueryManyAsync(x => true, ctl))
            {
                var next = UrlOrEmpty(item.ImageUrl);
                if (next == item.ImageUrl) continue;
                item.ImageUrl = next;
                if (await serviceDb.UpdateAsync(item, ctl)) updated++;
            }

            var orderDb = scope.ServiceProvider.GetRequiredService<OrderDatabaseAccess>();
            foreach (var order in await orderDb.QueryManyAsync(x => true, ctl))
            {
                var changed = false;
                foreach (var item in order.Items)
                {
                    var next = UrlOrEmpty(item.Image);
                    if (next == item.Image) continue;
                    item.Image = next;
                    changed = true;
                }
                if (changed && await orderDb.UpdateAsync(order, ctl)) updated++;
            }

            logger.LogInformation("Cloudinary media normalization updated {UpdatedCount} records.", updated);
        }

        private static bool NormalizeList(List<string> values, Func<string, string> normalize)
        {
            var next = values.Select(normalize).ToList();
            if (next.SequenceEqual(values, StringComparer.Ordinal)) return false;
            values.Clear();
            values.AddRange(next);
            return true;
        }

        private static Cloudinary CreateClient()
        {
            var account = Account.Value;
            var client = new Cloudinary(new global::CloudinaryDotNet.Account(account.CloudName, account.ApiKey, account.ApiSecret));
            client.Api.Secure = true;
            return client;
        }

        private static string Deliver(string publicId, string resourceType)
        {
            var clean = string.Join("/", publicId.Trim().Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(Uri.EscapeDataString));
            if (string.IsNullOrWhiteSpace(clean)) return LogoUrl;
            return $"https://res.cloudinary.com/{CloudName}/{resourceType}/upload/f_auto,q_auto/{clean}";
        }

        private static bool IsCloudinaryUrl(string value) =>
            value.Contains("res.cloudinary.com/", StringComparison.OrdinalIgnoreCase);

        private static string NormalizeCloudinaryUrl(string value)
        {
            var clean = value.Trim();
            if (clean.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                clean = "https://" + clean.Substring("http://".Length);
            }
            return clean.StartsWith("https://res.cloudinary.com/", StringComparison.OrdinalIgnoreCase)
                ? clean
                : "https://" + clean.TrimStart('/');
        }

        private static string? ResourceTypeFromCloudinaryUrl(string value)
        {
            if (value.Contains("/video/upload/", StringComparison.OrdinalIgnoreCase)) return "video";
            if (value.Contains("/image/upload/", StringComparison.OrdinalIgnoreCase)) return "image";
            if (value.Contains("/video/fetch/", StringComparison.OrdinalIgnoreCase)) return "video";
            if (value.Contains("/image/fetch/", StringComparison.OrdinalIgnoreCase)) return "image";
            return null;
        }

        private static string? PublicIdFromCloudinaryUrl(string value)
        {
            var marker = "/upload/";
            var index = value.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return null;

            var parts = value.Substring(index + marker.Length).Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return null;

            var skip = 0;
            if (parts[0].Contains(',') && !parts[0].Contains('/')) skip = 1;
            if (skip < parts.Length && IsVersionSegment(parts[skip])) skip++;

            return skip >= parts.Length ? null : string.Join("/", parts.Skip(skip));
        }

        private static bool IsVersionSegment(string value) =>
            value.Length > 1 && value[0] == 'v' && value.Skip(1).All(char.IsDigit);

        private static bool IsVideoPath(string value) =>
            AllowedVideos.Any(ext => value.Contains(ext, StringComparison.OrdinalIgnoreCase));

        private static DateTime ParseCreated(string? value) =>
            DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed
                : DateTime.MinValue;

        private static CloudAccount ReadAccount()
        {
            string? parsedCloud = null;
            string? parsedKey = null;
            string? parsedSecret = null;

            var rawUrl = Environment.GetEnvironmentVariable("CLOUDINARY_URL");
            if (!string.IsNullOrWhiteSpace(rawUrl)
                && Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)
                && string.Equals(uri.Scheme, "cloudinary", StringComparison.OrdinalIgnoreCase))
            {
                parsedCloud = uri.Host;
                var userInfo = Uri.UnescapeDataString(uri.UserInfo);
                var colon = userInfo.IndexOf(':');
                parsedKey = colon >= 0 ? userInfo[..colon] : userInfo;
                parsedSecret = colon >= 0 ? userInfo[(colon + 1)..] : "";
            }

            var cloud = FirstNonEmpty(Environment.GetEnvironmentVariable("CLOUDINARY_CLOUD_NAME"), parsedCloud) ?? "";
            var key = FirstNonEmpty(Environment.GetEnvironmentVariable("CLOUDINARY_API_KEY"), parsedKey) ?? "";
            var secret = FirstNonEmpty(Environment.GetEnvironmentVariable("CLOUDINARY_API_SECRET"), parsedSecret) ?? "";

            return new CloudAccount(cloud, key, secret);
        }

        private static string? FirstNonEmpty(params string?[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
    }
}
