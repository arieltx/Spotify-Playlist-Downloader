using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Text;

namespace SpotiFetch;

public sealed record VideoSearchCandidate(DownloadTrack Track, double MatchScore, bool IsLive)
{
    public string MatchDisplay => $"{Math.Clamp(MatchScore, 0, 1):P0}";
    public string VersionDisplay => IsLive ? "Marcada ao vivo" : "Sem marcador ao vivo";
}
public sealed record YouTubeCollection(string Name, List<DownloadTrack> Tracks, bool IsPlaylist);

public sealed class DownloadEngine
{
    private static readonly HttpClient Http = new();

    public async Task<List<VideoSearchCandidate>> SearchCandidatesAsync(
        DownloadTrack queryTrack, CancellationToken token, bool useChromeCookies = false,
        bool avoidLiveTracks = true, Action<string>? statusChanged = null)
    {
        var ytdlp = FindExecutable("yt-dlp.exe", "yt-dlp")
            ?? throw new FileNotFoundException("yt-dlp.exe não foi encontrado. Coloque-o junto do aplicativo ou adicione-o ao PATH.");
        var query = string.Join(" ", new[] { queryTrack.Title, queryTrack.Artist }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (string.IsNullOrWhiteSpace(query)) throw new InvalidOperationException("Digite o nome da música ou artista para pesquisar.");

        statusChanged?.Invoke("Buscando opções de áudio");
        var start = CreateYtDlpStartInfo(ytdlp);
        AddSearchOptions(start, useChromeCookies);
        start.ArgumentList.Add($"ytsearch20:{query}");
        var (exitCode, json, diagnostic) = await RunJsonProcessAsync(start, token);
        if (exitCode != 0 && useChromeCookies && IsChromeCookieCopyError(diagnostic))
        {
            statusChanged?.Invoke("Tentando pesquisar sem os cookies do Chrome");
            start = CreateYtDlpStartInfo(ytdlp);
            AddSearchOptions(start, false);
            start.ArgumentList.Add($"ytsearch20:{query}");
            (exitCode, json, diagnostic) = await RunJsonProcessAsync(start, token);
        }
        if (exitCode != 0) throw new InvalidOperationException(FormatYtDlpError(diagnostic));

        using var document = JsonDocument.Parse(json);
        var entries = document.RootElement.TryGetProperty("entries", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.Object).ToArray()
            : Array.Empty<JsonElement>();
        var candidates = entries
            .Where(entry => !avoidLiveTracks || !IsLiveCandidate(entry))
            .Select(entry => BuildCandidate(entry, queryTrack))
            .Where(candidate => candidate is not null)
            .Cast<VideoSearchCandidate>()
            .OrderByDescending(candidate => candidate.MatchScore)
            .ToList();
        if (candidates.Count == 0 && avoidLiveTracks && entries.Length > 0)
            throw new InvalidOperationException("Só encontrei opções identificadas como ao vivo. Desative 'Evitar versões ao vivo' para vê-las.");
        if (candidates.Count == 0)
            throw new InvalidOperationException($"Não encontrei resultados para: {query}");
        return candidates;
    }

    public async Task<YouTubeCollection> ResolveYouTubeInputAsync(
        string url, CancellationToken token, bool useChromeCookies = false)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || !IsYouTubeHost(uri.Host))
            throw new InvalidOperationException("Informe um link válido do YouTube ou YouTube Music.");
        var ytdlp = FindExecutable("yt-dlp.exe", "yt-dlp")
            ?? throw new FileNotFoundException("yt-dlp.exe não foi encontrado. Coloque-o junto do aplicativo ou adicione-o ao PATH.");
        var start = CreateYtDlpStartInfo(ytdlp);
        foreach (var arg in new[] { "--dump-single-json", "--flat-playlist", "--skip-download", "--no-warnings", "--quiet" })
            start.ArgumentList.Add(arg);
        if (useChromeCookies) AddCookies(start);
        start.ArgumentList.Add(uri.ToString());
        var (exitCode, json, diagnostic) = await RunJsonProcessAsync(start, token);
        if (exitCode != 0 && useChromeCookies && IsChromeCookieCopyError(diagnostic))
        {
            start = CreateYtDlpStartInfo(ytdlp);
            foreach (var arg in new[] { "--dump-single-json", "--flat-playlist", "--skip-download", "--no-warnings", "--quiet" })
                start.ArgumentList.Add(arg);
            start.ArgumentList.Add(uri.ToString());
            (exitCode, json, diagnostic) = await RunJsonProcessAsync(start, token);
        }
        if (exitCode != 0) throw new InvalidOperationException(FormatYtDlpError(diagnostic));

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var isPlaylist = root.TryGetProperty("_type", out var type) && type.ValueKind == JsonValueKind.String &&
                         type.GetString() is "playlist" or "multi_video";
        var name = ReadJsonString(root, "title") ?? (isPlaylist ? "Playlist do YouTube" : "Vídeo do YouTube");
        var tracks = new List<DownloadTrack>();
        if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in entries.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var track = BuildYouTubeTrack(entry, tracks.Count + 1);
                if (track is not null) tracks.Add(track);
            }
            if (isPlaylist && root.TryGetProperty("playlist_count", out var countValue) &&
                countValue.TryGetInt32(out var expectedCount) && expectedCount > tracks.Count)
                throw new InvalidOperationException($"O YouTube informou {expectedCount} itens, mas só {tracks.Count} puderam ser lidos. A playlist não foi carregada parcialmente.");
        }
        else
        {
            var track = BuildYouTubeTrack(root, 1);
            if (track is not null) tracks.Add(track);
        }
        if (tracks.Count == 0) throw new InvalidOperationException("O link do YouTube não retornou faixas disponíveis.");
        return new YouTubeCollection(name, tracks, isPlaylist);
    }

    public async Task<DownloadTrack> ResolveMediaLinkAsync(
        string url, CancellationToken token, bool useChromeCookies = false)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            throw new InvalidOperationException("O link precisa começar com http:// ou https://.");

        var fallbackTitle = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath)).Trim();
        if (string.IsNullOrWhiteSpace(fallbackTitle)) fallbackTitle = "Áudio vinculado";
        var fallback = new DownloadTrack
        {
            Number = 1,
            Title = fallbackTitle,
            Artist = "",
            SourceUrl = uri.ToString()
        };

        var ytdlp = FindExecutable("yt-dlp.exe", "yt-dlp");
        if (ytdlp is null) return fallback;

        try
        {
            ProcessStartInfo CreateInfo(bool includeCookies)
            {
                var start = CreateYtDlpStartInfo(ytdlp);
                foreach (var arg in new[] { "--dump-single-json", "--skip-download", "--no-playlist", "--no-warnings", "--quiet" })
                    start.ArgumentList.Add(arg);
                if (includeCookies) AddCookies(start);
                start.ArgumentList.Add(uri.ToString());
                return start;
            }

            var (exitCode, json, diagnostic) = await RunJsonProcessAsync(CreateInfo(useChromeCookies), token);
            if (exitCode != 0 && useChromeCookies && IsChromeCookieCopyError(diagnostic))
                (exitCode, json, diagnostic) = await RunJsonProcessAsync(CreateInfo(includeCookies: false), token);
            if (exitCode != 0 || string.IsNullOrWhiteSpace(json)) return fallback;

            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var title = FirstJsonString(root, "track", "title");
            var artist = FirstJsonString(root, "artist", "creator", "uploader", "channel") ?? "";
            var album = ReadJsonString(root, "album") ?? "";
            var artwork = ReadJsonString(root, "thumbnail");
            if (string.IsNullOrWhiteSpace(artwork) && root.TryGetProperty("thumbnails", out var thumbnails) && thumbnails.ValueKind == JsonValueKind.Array)
                artwork = thumbnails.EnumerateArray().Select(item => ReadJsonString(item, "url"))
                    .LastOrDefault(value => !string.IsNullOrWhiteSpace(value));
            var duration = root.TryGetProperty("duration", out var durationValue) &&
                           durationValue.ValueKind == JsonValueKind.Number && durationValue.TryGetDouble(out var seconds) && seconds > 0
                ? seconds : (double?)null;

            return new DownloadTrack
            {
                Number = 1,
                Title = string.IsNullOrWhiteSpace(title) ? fallback.Title : title.Trim(),
                Artist = artist.Trim(),
                Album = album,
                ArtworkUrl = artwork,
                SourceUrl = uri.ToString(),
                DurationSeconds = duration
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Metadata lookup is best-effort: retain the user's original URL so a supported direct link can still download.
            return fallback;
        }
    }

    public async Task DownloadAsync(
        DownloadTrack track,
        string outputDirectory,
        string bitrate,
        CancellationToken cancellationToken,
        Action<string>? statusChanged = null,
        Action<double>? progressChanged = null,
        bool useChromeCookies = false,
        Action<DownloadProgressInfo>? telemetryChanged = null,
        bool avoidLiveTracks = false)
    {
        var ytdlp = FindExecutable("yt-dlp.exe", "yt-dlp");
        if (ytdlp is null)
            throw new FileNotFoundException("yt-dlp.exe não foi encontrado. Coloque-o junto do aplicativo ou adicione-o ao PATH.");

        var ffmpeg = FindExecutable("ffmpeg.exe", "ffmpeg");
        if (ffmpeg is null)
            throw new FileNotFoundException("ffmpeg.exe não foi encontrado. Coloque-o junto do aplicativo ou adicione-o ao PATH.");

        Directory.CreateDirectory(outputDirectory);
        track.Bitrate = $"{bitrate} kbps";
        var safeTitle = SafeFilePart(track.Title);
        var fileName = string.IsNullOrWhiteSpace(track.Artist)
            ? safeTitle
            : $"{safeTitle} - {SafeFilePart(track.Artist)}";
        var workRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpotiFetch", "Work");
        var workDirectory = Path.Combine(workRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workRoot);
        Directory.CreateDirectory(workDirectory);
        var preserveWorkDirectory = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            string input;
            if (!string.IsNullOrWhiteSpace(track.SourceUrl))
            {
                input = track.SourceUrl!;
            }
            else
            {
                try
                {
                    input = await FindBestVideoAsync(ytdlp, track, cancellationToken, statusChanged, useChromeCookies, avoidLiveTracks);
                }
                catch (InvalidOperationException ex) when (
                    useChromeCookies && ex.Message.Contains("Could not copy Chrome cookie database", StringComparison.OrdinalIgnoreCase))
                {
                    statusChanged?.Invoke("Chrome está usando os cookies; tentando buscar sem autenticação do navegador");
                    useChromeCookies = false;
                    input = await FindBestVideoAsync(ytdlp, track, cancellationToken, statusChanged, useChromeCookies: false, avoidLiveTracks: avoidLiveTracks);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            var downloadArguments = new[]
            {
                "--no-playlist", "--no-continue", "--extract-audio", "--audio-format", "mp3",
                "--audio-quality", $"{bitrate}K", "--ffmpeg-location", ffmpeg,
                "--newline", "--no-warnings", "--no-embed-thumbnail", "--retry-sleep", "http:2",
                "--output", Path.Combine(workDirectory, fileName + ".%(ext)s"), input
            };
            var (exitCode, diagnostic) = await RunDownloadProcessAsync(
                ytdlp, workDirectory, downloadArguments, useChromeCookies,
                cancellationToken, statusChanged, progressChanged, telemetryChanged);

            if (exitCode != 0 && useChromeCookies && IsChromeCookieCopyError(diagnostic))
            {
                statusChanged?.Invoke("Não foi possível acessar os cookies do Chrome; tentando o download sem cookies");
                useChromeCookies = false;
                (exitCode, diagnostic) = await RunDownloadProcessAsync(
                    ytdlp, workDirectory, downloadArguments, useChromeCookies: false,
                    cancellationToken, statusChanged, progressChanged, telemetryChanged);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (exitCode != 0)
                throw new InvalidOperationException(FormatYtDlpError(diagnostic));

            var audioPath = Path.Combine(workDirectory, fileName + ".mp3");
            if (!File.Exists(audioPath))
                throw new InvalidOperationException("O download terminou, mas o arquivo MP3 não foi gerado.");
            statusChanged?.Invoke("Convertendo e aplicando tags");
            track.MetadataWarning = await ApplyTagsAsync(ffmpeg, audioPath, track, cancellationToken) ?? "";
            cancellationToken.ThrowIfCancellationRequested();
            string finalPath;
            try
            {
                finalPath = MoveToAvailableFileName(audioPath, outputDirectory, fileName, out var storageWarning);
                track.StorageWarning = storageWarning ?? "";
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                preserveWorkDirectory = true;
                throw new InvalidOperationException(
                    $"O áudio foi baixado, mas o Windows não permitiu salvá-lo em:\n{outputDirectory}\n\n" +
                    $"O arquivo temporário foi preservado em:\n{audioPath}\n\n" +
                    "Escolha outra pasta em Configurações ou permita o SpotiFetch no Acesso controlado a pastas do Windows.", ex);
            }
            track.FileSizeBytes = new FileInfo(finalPath).Length;
            track.FilePath = finalPath;
            track.CompletedAt = DateTime.Now;
            progressChanged?.Invoke(100);
        }
        finally
        {
            if (preserveWorkDirectory)
                statusChanged?.Invoke($"Arquivo temporário preservado para recuperação: {workDirectory}");
            else
                await CleanupWorkDirectoryAsync(workDirectory, statusChanged);
        }
    }

    private static async Task<(int ExitCode, string Diagnostic)> RunDownloadProcessAsync(
        string ytdlp,
        string workingDirectory,
        IReadOnlyList<string> arguments,
        bool useChromeCookies,
        CancellationToken cancellationToken,
        Action<string>? statusChanged,
        Action<double>? progressChanged,
        Action<DownloadProgressInfo>? telemetryChanged)
    {
        var start = new ProcessStartInfo
        {
            FileName = ytdlp,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        for (var i = 0; i < arguments.Count; i++)
        {
            if (useChromeCookies && i == arguments.Count - 1)
            {
                start.ArgumentList.Add("--cookies-from-browser");
                start.ArgumentList.Add("chrome");
            }
            start.ArgumentList.Add(arguments[i]);
        }

        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => ReportLine(e.Data, statusChanged, progressChanged, telemetryChanged);
        var errorLines = new List<string>();
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) lock (errorLines) errorLines.Add(e.Data);
            ReportLine(e.Data, statusChanged, progressChanged, telemetryChanged);
        };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var killOnCancel = cancellationToken.Register(() => TryKillProcessTree(process));
        try { await process.WaitForExitAsync(cancellationToken); }
        catch (OperationCanceledException)
        {
            await EnsureProcessStoppedAsync(process);
            throw;
        }
        cancellationToken.ThrowIfCancellationRequested();
        string diagnostic;
        lock (errorLines) diagnostic = string.Join(" | ", errorLines.TakeLast(5));
        return (process.ExitCode, diagnostic);
    }

    private static bool IsChromeCookieCopyError(string detail) =>
        detail.Contains("Could not copy Chrome cookie database", StringComparison.OrdinalIgnoreCase);

    private static ProcessStartInfo CreateYtDlpStartInfo(string executable) => new()
    {
        FileName = executable, UseShellExecute = false, RedirectStandardOutput = true,
        RedirectStandardError = true, CreateNoWindow = true
    };

    private static void AddSearchOptions(ProcessStartInfo start, bool useCookies)
    {
        foreach (var arg in new[] { "--dump-single-json", "--flat-playlist", "--skip-download", "--no-warnings", "--quiet" })
            start.ArgumentList.Add(arg);
        if (useCookies) AddCookies(start);
    }

    private static void AddCookies(ProcessStartInfo start)
    {
        start.ArgumentList.Add("--cookies-from-browser");
        start.ArgumentList.Add("chrome");
    }

    private static async Task<(int ExitCode, string Output, string Diagnostic)> RunJsonProcessAsync(
        ProcessStartInfo start, CancellationToken token)
    {
        using var process = new Process { StartInfo = start };
        process.Start();
        using var killOnCancel = token.Register(() => TryKillProcessTree(process));
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            await EnsureProcessStoppedAsync(process);
            throw;
        }
        token.ThrowIfCancellationRequested();
        return (process.ExitCode, await stdout, await stderr);
    }

    private static bool IsYouTubeHost(string host) =>
        host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("youtube-nocookie.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".youtube-nocookie.com", StringComparison.OrdinalIgnoreCase);

    private static VideoSearchCandidate? BuildCandidate(JsonElement entry, DownloadTrack query)
    {
        var track = BuildYouTubeTrack(entry, 1);
        return track is null ? null : new VideoSearchCandidate(track, ScoreCandidate(entry, query), IsLiveCandidate(entry));
    }

    private static DownloadTrack? BuildYouTubeTrack(JsonElement entry, int number)
    {
        var id = ReadJsonString(entry, "id");
        var title = FirstJsonString(entry, "track", "title");
        if (string.IsNullOrWhiteSpace(title)) return null;
        var url = ReadJsonString(entry, "webpage_url") ?? ReadJsonString(entry, "original_url") ?? ReadJsonString(entry, "url");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var videoUri) || !IsYouTubeHost(videoUri.Host))
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            url = $"https://www.youtube.com/watch?v={Uri.EscapeDataString(id)}";
        }
        var artist = FirstJsonString(entry, "artist", "creator", "uploader", "channel");
        var album = ReadJsonString(entry, "album") ?? "";
        var artwork = ReadJsonString(entry, "thumbnail");
        if (string.IsNullOrWhiteSpace(artwork) && entry.TryGetProperty("thumbnails", out var thumbnails) && thumbnails.ValueKind == JsonValueKind.Array)
            artwork = thumbnails.EnumerateArray().Select(item => ReadJsonString(item, "url"))
                .LastOrDefault(value => !string.IsNullOrWhiteSpace(value));
        double? duration = entry.TryGetProperty("duration", out var durationValue) &&
                           durationValue.ValueKind == JsonValueKind.Number && durationValue.TryGetDouble(out var seconds) && seconds > 0
            ? seconds : null;
        return new DownloadTrack
        {
            Number = number, Title = title.Trim(), Artist = artist ?? "", Album = album,
            ArtworkUrl = artwork, SourceUrl = url, DurationSeconds = duration
        };
    }

    private static string? FirstJsonString(JsonElement node, params string[] keys) =>
        keys.Select(key => ReadJsonString(node, key)).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static string? ReadJsonString(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private async Task<string> FindBestVideoAsync(
        string ytdlp, DownloadTrack track, CancellationToken token, Action<string>? statusChanged,
        bool useChromeCookies, bool avoidLiveTracks)
    {
        var candidates = await SearchCandidatesAsync(track, token, useChromeCookies, avoidLiveTracks, statusChanged);
        return candidates[0].Track.SourceUrl!;
    }

    private static readonly Regex LiveTitlePattern = new(
        @"(?:\((?:[^)]*\b(?:live|ao vivo)\b[^)]*)\)|\[(?:[^\]]*\b(?:live|ao vivo)\b[^\]]*)\]|\b(?:ao vivo|vers[aã]o ao vivo|grava[cç][aã]o ao vivo)\b|\blive\s+(?:at|from|in|version|session|performance|concert)\b|\blive$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static bool IsLiveCandidate(JsonElement candidate)
    {
        if (candidate.TryGetProperty("is_live", out var liveFlag) && liveFlag.ValueKind == JsonValueKind.True)
            return true;
        if (candidate.TryGetProperty("live_status", out var liveStatus) && liveStatus.ValueKind == JsonValueKind.String &&
            liveStatus.GetString() is "is_live" or "is_upcoming" or "was_live")
            return true;
        var title = candidate.TryGetProperty("title", out var titleValue) && titleValue.ValueKind == JsonValueKind.String
            ? titleValue.GetString() ?? ""
            : "";
        return LiveTitlePattern.IsMatch(title);
    }

    private static string FormatYtDlpError(string detail)
    {
        if (IsChromeCookieCopyError(detail))
            return "O yt-dlp não conseguiu ler o banco de cookies do Chrome. O SpotiFetch tentou continuar sem cookies, mas ainda houve falha. Feche o Chrome ou desative o uso dos cookies nas configurações e tente novamente. Detalhe: " + detail;
        if (detail.Contains("Failed to decrypt with DPAPI", StringComparison.OrdinalIgnoreCase))
            return "O Windows/Chrome protegeu os cookies com uma chave que o yt-dlp não conseguiu descriptografar. Use uma sessão do YouTube autenticada no Edge ou importe um arquivo cookies.txt exportado localmente. Detalhe: " + detail;
        if (detail.Contains("not a bot", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("sign in to confirm", StringComparison.OrdinalIgnoreCase))
            return "O YouTube bloqueou a busca automatizada. Ative 'Usar cookies do Chrome' nas configurações, entre no YouTube pelo Chrome e tente novamente. Detalhe: " + detail;
        return string.IsNullOrWhiteSpace(detail)
            ? "yt-dlp terminou com erro sem informar detalhes. Verifique a aba Atividade."
            : "yt-dlp terminou com erro: " + detail;
    }

    private static double ScoreCandidate(JsonElement candidate, DownloadTrack track)
    {
        var title = candidate.TryGetProperty("title", out var titleValue) ? titleValue.GetString() ?? "" : "";
        var creator = FirstJsonString(candidate, "artist", "creator", "uploader", "channel") ?? "";
        var queryTokens = Tokens($"{track.Title} {track.Artist}");
        var titleTokens = Tokens($"{title} {creator}");
        var overlap = queryTokens.Count == 0 ? 0 : queryTokens.Intersect(titleTokens).Count() / (double)queryTokens.Count;
        var score = overlap * 0.72;
        if (track.DurationSeconds is > 0 && candidate.TryGetProperty("duration", out var durationValue) &&
            durationValue.TryGetDouble(out var duration) && duration > 0)
        {
            var relativeDifference = Math.Abs(duration - track.DurationSeconds.Value) / track.DurationSeconds.Value;
            score += Math.Max(0, 1 - relativeDifference) * 0.28;
        }
        else score += overlap * 0.28;
        return score;
    }

    private static HashSet<string> Tokens(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder();
        foreach (var character in normalized)
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(character);
        return Regex.Matches(builder.ToString().ToLowerInvariant(), @"[a-z0-9]+")
            .Select(match => match.Value)
            .Where(token => token.Length > 1)
            .ToHashSet();
    }

    private static async Task<string?> ApplyTagsAsync(string ffmpeg, string audioPath, DownloadTrack track, CancellationToken token)
    {
        var coverPath = Path.Combine(Path.GetTempPath(), $"Fetch-cover-{Guid.NewGuid():N}.jpg");
        var taggedPath = Path.Combine(Path.GetDirectoryName(audioPath)!, $".Fetch-{Guid.NewGuid():N}.mp3");
        var hasCover = false;
        string? warning = null;
        try
        {
            if (Uri.TryCreate(track.ArtworkUrl, UriKind.Absolute, out var artworkUri) && artworkUri.Scheme == Uri.UriSchemeHttps)
            {
                try
                {
                    var data = await Http.GetByteArrayAsync(artworkUri, token);
                    await File.WriteAllBytesAsync(coverPath, data, token);
                    hasCover = data.Length > 0;
                    if (!hasCover) warning = "A imagem da capa veio vazia; o arquivo será salvo com tags de texto.";
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
                {
                    warning = $"Não foi possível carregar a capa; o arquivo será salvo com tags de texto. {ex.Message}";
                }
            }

            async Task<(int ExitCode, string Error)> RunTaggingAsync(bool includeCover)
            {
                if (File.Exists(taggedPath)) File.Delete(taggedPath);
                var start = new ProcessStartInfo
                {
                    FileName = ffmpeg, UseShellExecute = false, RedirectStandardOutput = true,
                    RedirectStandardError = true, CreateNoWindow = true
                };
                foreach (var arg in new[] { "-y", "-i", audioPath }) start.ArgumentList.Add(arg);
                if (includeCover) { start.ArgumentList.Add("-i"); start.ArgumentList.Add(coverPath); }
                foreach (var arg in new[] { "-map", "0:a:0" }) start.ArgumentList.Add(arg);
                if (includeCover) { start.ArgumentList.Add("-map"); start.ArgumentList.Add("1:v:0"); }
                foreach (var arg in new[] { "-c:a", "copy" }) start.ArgumentList.Add(arg);
                if (includeCover)
                    foreach (var arg in new[] { "-c:v", "mjpeg", "-disposition:v:0", "attached_pic" }) start.ArgumentList.Add(arg);
                foreach (var arg in new[] { "-id3v2_version", "3", "-metadata", $"title={track.Title}", "-metadata", $"artist={track.Artist}" }) start.ArgumentList.Add(arg);
                if (!string.IsNullOrWhiteSpace(track.Album))
                    foreach (var arg in new[] { "-metadata", $"album={track.Album}" }) start.ArgumentList.Add(arg);
                start.ArgumentList.Add(taggedPath);

                using var process = new Process { StartInfo = start };
                process.Start();
                using var killOnCancel = token.Register(() => TryKillProcessTree(process));
                var stdout = process.StandardOutput.ReadToEndAsync(token);
                var stderr = process.StandardError.ReadToEndAsync(token);
                try { await process.WaitForExitAsync(token); }
                catch (OperationCanceledException)
                {
                    await EnsureProcessStoppedAsync(process);
                    throw;
                }
                _ = await stdout;
                var error = await stderr;
                token.ThrowIfCancellationRequested();
                return (process.ExitCode, error);
            }

            var result = await RunTaggingAsync(hasCover);
            if ((result.ExitCode != 0 || !File.Exists(taggedPath)) && hasCover)
            {
                warning = $"A capa não pôde ser incorporada; as tags serão tentadas sem ela. {result.Error.Trim()}";
                result = await RunTaggingAsync(includeCover: false);
            }
            if (result.ExitCode == 0 && File.Exists(taggedPath))
            {
                File.Move(taggedPath, audioPath, overwrite: true);
                return warning;
            }
            return $"Não foi possível aplicar as tags MP3; o áudio foi preservado. {result.Error.Trim()}";
        }
        finally
        {
            if (File.Exists(coverPath)) File.Delete(coverPath);
            if (File.Exists(taggedPath)) File.Delete(taggedPath);
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static async Task EnsureProcessStoppedAsync(Process process)
    {
        TryKillProcessTree(process);
        try { await process.WaitForExitAsync(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static string MoveToAvailableFileName(string sourcePath, string outputDirectory, string baseName, out string? warning)
    {
        warning = null;
        for (var suffix = 1; ; suffix++)
        {
            var fileName = suffix == 1 ? $"{baseName}.mp3" : $"{baseName} ({suffix}).mp3";
            var destination = Path.Combine(outputDirectory, fileName);
            if (File.Exists(destination)) continue;
            try
            {
                if (string.Equals(Path.GetPathRoot(sourcePath), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase))
                    File.Move(sourcePath, destination);
                else
                    File.Copy(sourcePath, destination);
                return destination;
            }
            catch (IOException) when (File.Exists(destination)) { }
            catch (UnauthorizedAccessException) when (File.Exists(destination)) { }
            catch (UnauthorizedAccessException moveError)
            {
                try
                {
                    File.Copy(sourcePath, destination);
                    warning = "O Windows bloqueou a movimentação direta; o arquivo foi copiado para a pasta de destino.";
                    return destination;
                }
                catch (IOException) when (File.Exists(destination)) { }
                catch (Exception copyError) when (copyError is UnauthorizedAccessException or IOException)
                {
                    try
                    {
                        var recoveryDirectory = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "SpotiFetch", "Recovered");
                        Directory.CreateDirectory(recoveryDirectory);
                        var recoveredPath = CopyToAvailableFileName(sourcePath, recoveryDirectory, baseName);
                        warning = $"Sem permissão na pasta escolhida. O arquivo foi preservado em: {recoveredPath}";
                        return recoveredPath;
                    }
                    catch (Exception recoveryError) when (recoveryError is UnauthorizedAccessException or IOException)
                    {
                        throw new IOException(
                            $"Não foi possível gravar em '{outputDirectory}' nem criar uma cópia de recuperação. " +
                            $"O temporário permanece em '{sourcePath}'.", new AggregateException(moveError, copyError, recoveryError));
                    }
                }
            }
        }
    }

    private static string CopyToAvailableFileName(string sourcePath, string outputDirectory, string baseName)
    {
        for (var suffix = 1; ; suffix++)
        {
            var name = suffix == 1 ? $"{baseName}.mp3" : $"{baseName} ({suffix}).mp3";
            var destination = Path.Combine(outputDirectory, name);
            if (File.Exists(destination)) continue;
            try
            {
                File.Copy(sourcePath, destination);
                return destination;
            }
            catch (IOException) when (File.Exists(destination)) { }
        }
    }

    private static async Task CleanupWorkDirectoryAsync(string path, Action<string>? statusChanged)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                await Task.Delay(150 * (attempt + 1));
            }
            catch (UnauthorizedAccessException) when (attempt < 4)
            {
                await Task.Delay(150 * (attempt + 1));
            }
            catch (Exception ex)
            {
                statusChanged?.Invoke($"Não foi possível remover arquivos temporários: {ex.Message}");
                return;
            }
        }
        statusChanged?.Invoke("Alguns arquivos temporários ficaram em uma pasta .Fetch-* dentro da pasta de saída.");
    }

    private static void ReportLine(string? line, Action<string>? callback, Action<double>? progressChanged,
        Action<DownloadProgressInfo>? telemetryChanged)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var match = Regex.Match(line, @"(?<percent>\d{1,3}(?:\.\d+)?)%");
        if (match.Success && double.TryParse(match.Groups["percent"].Value, NumberStyles.Number,
                CultureInfo.InvariantCulture, out var percent))
        {
            progressChanged?.Invoke(percent);
            var speedMatch = Regex.Match(line, @"\bat\s+(?<speed>[\d.,]+\s*(?:KiB/s|MiB/s|GiB/s|kB/s|MB/s|GB/s))", RegexOptions.IgnoreCase);
            var totalMatch = Regex.Match(line, @"\bof\s+(?<total>[\d.,]+\s*(?:KiB|MiB|GiB|kB|MB|GB))", RegexOptions.IgnoreCase);
            var speed = speedMatch.Success ? speedMatch.Groups["speed"].Value : "—";
            var total = totalMatch.Success ? ParseByteSize(totalMatch.Groups["total"].Value) : null;
            long? downloaded = total is > 0 ? (long)(total.Value * percent / 100d) : null;
            telemetryChanged?.Invoke(new DownloadProgressInfo(percent, speed, downloaded, total));
            callback?.Invoke(speed == "—" ? $"Baixando {percent:0}%" : $"Baixando {percent:0}% · {speed}");
        }
    }

    private static long? ParseByteSize(string value)
    {
        var match = Regex.Match(value, @"(?<number>[\d.,]+)\s*(?<unit>KiB|MiB|GiB|kB|MB|GB)", RegexOptions.IgnoreCase);
        if (!match.Success || !double.TryParse(match.Groups["number"].Value.Replace(',', '.'), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var amount)) return null;
        var unit = match.Groups["unit"].Value.ToLowerInvariant();
        var multiplier = unit switch
        {
            "kib" => 1024d, "mib" => 1024d * 1024, "gib" => 1024d * 1024 * 1024,
            "kb" => 1000d, "mb" => 1000d * 1000, "gb" => 1000d * 1000 * 1000,
            _ => 1d
        };
        return (long)(amount * multiplier);
    }

    private static string? FindExecutable(string fileName, string pathName)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && folder is not null; i++, folder = folder.Parent)
        {
            var candidate = Path.Combine(folder.FullName, fileName);
            if (File.Exists(candidate)) return candidate;
        }
        return FindOnPath(pathName);
    }

    private static string? FindOnPath(string name)
    {
        var extensions = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? new[] { "" }
            : (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT")
                .Split(';', StringSplitOptions.RemoveEmptyEntries);
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        foreach (var extension in extensions)
        {
            var candidate = Path.Combine(directory.Trim('"'), name + extension);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string SafeFilePart(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(cleaned) ? "Faixa" : cleaned;
    }
}
