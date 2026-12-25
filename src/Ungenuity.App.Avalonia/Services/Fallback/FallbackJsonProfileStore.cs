using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.App.Avalonia.Services.Fallback;

/// <summary>
/// Cross-platform JSON profile store using atomic temp-file writes, with an automatic in-memory fallback
/// when the config directory is unavailable or read-only.
/// </summary>
public sealed class FallbackJsonProfileStore : IProfileStore
{
    private const int CurrentSchemaVersion = 1;

    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private ProfileStoreDocument? _inMemoryDocument;

    public FallbackJsonProfileStore(string? filePathOverride = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePathOverride)
            ? GetDefaultFilePath()
            : Path.GetFullPath(filePathOverride.Trim());
    }

    public string FilePath { get; }

    public static string GetDefaultFilePath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
        {
            appData = Path.GetTempPath();
        }

        return Path.Combine(appData, "Ungenuity", "profiles.json");
    }

    public async Task<IReadOnlyList<UserProfile>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProfileStoreDocument document = await LoadOrInitializeLockedAsync(cancellationToken).ConfigureAwait(false);
            return document.Profiles.AsReadOnly();
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<UserProfile?> LoadAsync(string profileId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProfileStoreDocument document = await LoadOrInitializeLockedAsync(cancellationToken).ConfigureAwait(false);
            return document.Profiles.FirstOrDefault(
                p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveAsync(UserProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Name);

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProfileStoreDocument document = await LoadOrInitializeLockedAsync(cancellationToken).ConfigureAwait(false);
            int existingIndex = document.Profiles.FindIndex(
                p => string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase));

            if (existingIndex >= 0)
            {
                document.Profiles[existingIndex] = profile;
            }
            else
            {
                document.Profiles.Add(profile);
            }

            if (string.IsNullOrWhiteSpace(document.ActiveProfileId))
            {
                document = document with { ActiveProfileId = profile.Id };
            }

            await PersistLockedAsync(document, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task DeleteAsync(string profileId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProfileStoreDocument document = await LoadOrInitializeLockedAsync(cancellationToken).ConfigureAwait(false);
            int removed = document.Profiles.RemoveAll(
                p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));

            if (removed == 0)
            {
                return;
            }

            string? nextActiveId = string.Equals(document.ActiveProfileId, profileId, StringComparison.OrdinalIgnoreCase)
                ? document.Profiles.FirstOrDefault()?.Id
                : document.ActiveProfileId;

            document = document with { ActiveProfileId = nextActiveId };
            await PersistLockedAsync(document, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<string?> GetActiveProfileIdAsync(CancellationToken cancellationToken = default)
    {
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProfileStoreDocument document = await LoadOrInitializeLockedAsync(cancellationToken).ConfigureAwait(false);
            return document.ActiveProfileId;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SetActiveProfileIdAsync(string? profileId, CancellationToken cancellationToken = default)
    {
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProfileStoreDocument document = await LoadOrInitializeLockedAsync(cancellationToken).ConfigureAwait(false);

            if (profileId is not null)
            {
                UserProfile? matched = document.Profiles.FirstOrDefault(
                    p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));

                if (matched is null)
                {
                    throw new KeyNotFoundException($"Profile '{profileId}' was not found in '{FilePath}'.");
                }

                profileId = matched.Id;
            }

            document = document with { ActiveProfileId = profileId };
            await PersistLockedAsync(document, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private async Task<ProfileStoreDocument> LoadOrInitializeLockedAsync(CancellationToken cancellationToken)
    {
        if (_inMemoryDocument is not null)
        {
            return _inMemoryDocument;
        }

        try
        {
            if (!File.Exists(FilePath))
            {
                ProfileStoreDocument seeded = CreateSeedDocument();
                await PersistLockedAsync(seeded, cancellationToken).ConfigureAwait(false);
                return seeded;
            }

            string json = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                ProfileStoreDocument seeded = CreateSeedDocument();
                await PersistLockedAsync(seeded, cancellationToken).ConfigureAwait(false);
                return seeded;
            }

            ProfileStoreDocument? loaded = JsonSerializer.Deserialize<ProfileStoreDocument>(json, SerializerOptions);
            if (loaded is null || loaded.Profiles is null)
            {
                ProfileStoreDocument seeded = CreateSeedDocument();
                await PersistLockedAsync(seeded, cancellationToken).ConfigureAwait(false);
                return seeded;
            }

            return loaded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _inMemoryDocument = CreateSeedDocument();
            return _inMemoryDocument;
        }
    }

    private async Task PersistLockedAsync(ProfileStoreDocument document, CancellationToken cancellationToken)
    {
        if (_inMemoryDocument is not null)
        {
            _inMemoryDocument = document;
            return;
        }

        string json = JsonSerializer.Serialize(document, SerializerOptions);
        try
        {
            await WriteAtomicallyAsync(FilePath, json, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _inMemoryDocument = document;
        }
    }

    private static async Task WriteAtomicallyAsync(string targetPath, string content, CancellationToken cancellationToken)
    {
        string fullTargetPath = Path.GetFullPath(targetPath);
        string? directory = Path.GetDirectoryName(fullTargetPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new IOException($"Target path '{targetPath}' must include a directory.");
        }

        Directory.CreateDirectory(directory);
        string tempPath = Path.Combine(directory, $"{Path.GetFileName(fullTargetPath)}.{Guid.NewGuid():N}.tmp");
        byte[] payload = Utf8WithoutBom.GetBytes(content);

        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, fullTargetPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup of failed temp write.
            }

            throw;
        }
    }

    private static ProfileStoreDocument CreateSeedDocument()
    {
        var defaults = UserProfile.CreateDefaultProfiles().ToList();
        string activeId = OperatingSystem.IsLinux() &&
            defaults.Any(p => string.Equals(p.Id, "competitive-fps", StringComparison.OrdinalIgnoreCase))
            ? "competitive-fps"
            : defaults[0].Id;
        return new ProfileStoreDocument(
            CurrentSchemaVersion,
            activeId,
            defaults);
    }

    private sealed record ProfileStoreDocument(
        int SchemaVersion,
        string? ActiveProfileId,
        List<UserProfile> Profiles);
}
