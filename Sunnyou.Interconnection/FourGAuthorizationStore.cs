using System.IO;
using System.Text.Json;

namespace Sunnyou.Interconnection;

internal sealed class FourGAuthorizationStore(string path)
{
    private sealed record State
    {
        public required int Version { get; init; }
        public required bool AuthorizationControlEnabled { get; init; }
        public required bool IsLocked { get; init; }
        public required ushort RemainingAuthorizationCount { get; init; }
        public required bool IsUnlimitedAuthorization { get; init; }
    }

    public bool Exists => File.Exists(path) || File.Exists(path + ".bak");

    public FourGOptions Load(FourGOptions legacy)
    {
        if (!Exists)
        {
            return Copy(legacy);
        }

        // A recovered grant is never reused: restart policy locks it before use.
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            try
            {
                var state = JsonSerializer.Deserialize<State>(File.ReadAllText(candidate))
                    ?? throw new InvalidDataException("Empty 4G authorization state.");
                if (state.Version != 1
                    || (state.IsUnlimitedAuthorization && (state.IsLocked || state.RemainingAuthorizationCount != 0))
                    || (!state.AuthorizationControlEnabled && (state.IsLocked || state.IsUnlimitedAuthorization || state.RemainingAuthorizationCount != 0)))
                {
                    throw new InvalidDataException("Invalid 4G authorization state.");
                }

                var restored = new FourGOptions
                {
                    Enabled = true,
                    AuthorizationControlEnabled = state.AuthorizationControlEnabled,
                    IsLocked = state.IsLocked,
                    RemainingAuthorizationCount = state.RemainingAuthorizationCount,
                    IsUnlimitedAuthorization = state.IsUnlimitedAuthorization
                };
                if (candidate != path)
                    FourGAuthorizationPolicy.Lock(restored);
                return restored;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                // Try the backup; never default to an unlocked state.
            }
        }

        throw new InvalidDataException("4G authorization state and backup cannot be read.");
    }

    public void Save(FourGOptions settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var state = new State
        {
            Version = 1,
            AuthorizationControlEnabled = settings.AuthorizationControlEnabled,
            IsLocked = settings.IsLocked,
            RemainingAuthorizationCount = settings.RemainingAuthorizationCount,
            IsUnlimitedAuthorization = settings.IsUnlimitedAuthorization
        };
        var temporary = path + ".tmp";
        using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, state);
            file.Flush(flushToDisk: true);
        }

        if (File.Exists(path))
        {
            File.Replace(temporary, path, path + ".bak");
        }
        else
        {
            File.Move(temporary, path);
            File.Copy(path, path + ".bak", overwrite: true);
        }
    }

    public static FourGOptions Copy(FourGOptions source) => new()
    {
        Enabled = source.Enabled,
        AuthorizationControlEnabled = source.AuthorizationControlEnabled,
        IsLocked = source.IsLocked,
        RemainingAuthorizationCount = source.RemainingAuthorizationCount,
        IsUnlimitedAuthorization = source.IsUnlimitedAuthorization
    };
}
