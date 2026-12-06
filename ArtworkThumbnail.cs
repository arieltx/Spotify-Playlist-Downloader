using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace SpotiFetch;

/// <summary>Loads small album thumbnails asynchronously for virtualized player rows.</summary>
public sealed class ArtworkThumbnail : Image
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly ConcurrentDictionary<string, Lazy<Task<BitmapSource>>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private long _requestVersion;

    public static readonly DependencyProperty ArtworkUrlProperty = DependencyProperty.Register(
        nameof(ArtworkUrl), typeof(string), typeof(ArtworkThumbnail),
        new PropertyMetadata(null, OnArtworkUrlChanged));

    public static readonly DependencyProperty AudioFilePathProperty = DependencyProperty.Register(
        nameof(AudioFilePath), typeof(string), typeof(ArtworkThumbnail),
        new PropertyMetadata(null, OnArtworkUrlChanged));

    public string? ArtworkUrl
    {
        get => (string?)GetValue(ArtworkUrlProperty);
        set => SetValue(ArtworkUrlProperty, value);
    }

    public string? AudioFilePath
    {
        get => (string?)GetValue(AudioFilePathProperty);
        set => SetValue(AudioFilePathProperty, value);
    }

    private static void OnArtworkUrlChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        // Both bindings can change as a virtualized ListBox row is recycled.
        // Always load from the control's current URL and file path together.
        if (sender is ArtworkThumbnail image) _ = image.LoadArtworkAsync(image.ArtworkUrl, image.AudioFilePath);
    }

    private async Task LoadArtworkAsync(string? url, string? filePath)
    {
        var requestVersion = Interlocked.Increment(ref _requestVersion);
        Source = null;
        var uri = Uri.TryCreate(url, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps ? parsed : null;
        var audioKey = GetAudioCacheKey(filePath);
        var cacheKey = uri is not null ? $"url:{uri.AbsoluteUri}|{audioKey}" : audioKey;
        if (cacheKey is null) return;

        var lazyImage = Cache.GetOrAdd(cacheKey,
            _ => new Lazy<Task<BitmapSource>>(() => LoadAndDecodeAsync(uri, filePath), LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            var bitmap = await lazyImage.Value;
            if (requestVersion == Interlocked.Read(ref _requestVersion) &&
                string.Equals(ArtworkUrl, url, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(AudioFilePath, filePath, StringComparison.OrdinalIgnoreCase))
                Source = bitmap;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or InvalidOperationException)
        {
            if (Cache.TryGetValue(cacheKey, out var cached) && ReferenceEquals(cached, lazyImage))
                Cache.TryRemove(cacheKey, out _);
        }
    }

    private static string? GetAudioCacheKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? $"file:{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}" : null;
        }
        catch (IOException) { return null; }
    }

    private static async Task<BitmapSource> LoadAndDecodeAsync(Uri? uri, string? audioPath)
    {
        byte[]? bytes = null;
        if (uri is not null)
        {
            try { bytes = await Http.GetByteArrayAsync(uri); }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
        }

        if ((bytes is null || bytes.Length == 0) && !string.IsNullOrWhiteSpace(audioPath))
            bytes = await ExtractEmbeddedCoverAsync(audioPath);
        if (bytes is null || bytes.Length == 0) throw new IOException("Nenhuma capa encontrada para a faixa.");

        return await Task.Run(() =>
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 48;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return (BitmapSource)image;
        });
    }

    private static async Task<byte[]?> ExtractEmbeddedCoverAsync(string audioPath)
    {
        var ffmpeg = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"),
            Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory, "ffmpeg.exe")
        }.FirstOrDefault(File.Exists) ?? "ffmpeg.exe";
        var artworkDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpotiFetch", "Artwork");
        Directory.CreateDirectory(artworkDirectory);
        var temporaryImage = Path.Combine(artworkDirectory, $".library-cover-{Guid.NewGuid():N}.jpg");
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = ffmpeg, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var argument in new[] { "-v", "error", "-y", "-i", audioPath, "-map", "0:v:0", "-frames:v", "1", "-f", "image2", temporaryImage })
                start.ArgumentList.Add(argument);

            using var process = new Process { StartInfo = start };
            process.Start();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
                return null;
            }
            await stdout;
            await stderr;
            return process.ExitCode == 0 && File.Exists(temporaryImage)
                ? await File.ReadAllBytesAsync(temporaryImage)
                : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
        finally
        {
            try { if (File.Exists(temporaryImage)) File.Delete(temporaryImage); }
            catch (IOException) { }
        }
    }
}
