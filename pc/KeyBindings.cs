using System.IO;
using System.Text.Json;
using System.Windows.Input;

namespace Rewind.Pc;

internal enum GamePlatform { Fc, Md, Arcade, NeoGeo }

internal sealed record BindingAction(string Id, string Label, int Bit, Key FirstDefault, Key SecondDefault);

internal sealed class PlatformDefinition(GamePlatform platform, string name, BindingAction[] actions)
{
    public GamePlatform Platform { get; } = platform;
    public string Name { get; } = name;
    public BindingAction[] Actions { get; } = actions;
    public override string ToString() => Name;
}

internal static class Platforms
{
    public static readonly PlatformDefinition[] All =
    [
        new(GamePlatform.Fc, "FC",
        [
            new("up", "上", 4, Key.Up, Key.W),
            new("down", "下", 5, Key.Down, Key.S),
            new("left", "左", 6, Key.Left, Key.A),
            new("right", "右", 7, Key.Right, Key.D),
            new("b", "B", 0, Key.Z, Key.G),
            new("a", "A", 8, Key.X, Key.H),
            new("turbo_b", "连发 B", 1, Key.C, Key.J),
            new("turbo_a", "连发 A", 9, Key.V, Key.K),
            new("select", "Select（选择）", 2, Key.RightShift, Key.R),
            new("start", "Start（开始）", 3, Key.Enter, Key.T),
        ]),
        new(GamePlatform.Md, "MD / 世嘉五代",
        [
            new("up", "上", 4, Key.Up, Key.W),
            new("down", "下", 5, Key.Down, Key.S),
            new("left", "左", 6, Key.Left, Key.A),
            new("right", "右", 7, Key.Right, Key.D),
            new("a", "A", 0, Key.Z, Key.G),
            new("b", "B", 8, Key.X, Key.H),
            new("c", "C", 1, Key.C, Key.J),
            new("x", "X", 9, Key.V, Key.K),
            new("y", "Y", 10, Key.B, Key.U),
            new("z", "Z", 11, Key.N, Key.M),
            new("start", "Start（开始）", 3, Key.Enter, Key.T),
        ]),
        new(GamePlatform.Arcade, "ARC",
        [
            new("up", "上", 4, Key.Up, Key.W),
            new("down", "下", 5, Key.Down, Key.S),
            new("left", "左", 6, Key.Left, Key.A),
            new("right", "右", 7, Key.Right, Key.D),
            new("b1", "按钮 1", 0, Key.Z, Key.G),
            new("b2", "按钮 2", 8, Key.X, Key.H),
            new("b3", "按钮 3", 1, Key.C, Key.J),
            new("b4", "按钮 4", 9, Key.V, Key.K),
            new("b5", "按钮 5", 10, Key.B, Key.U),
            new("b6", "按钮 6", 11, Key.N, Key.M),
            new("select", "投币", 2, Key.RightShift, Key.R),
            new("start", "开始", 3, Key.Enter, Key.T),
        ]),
        new(GamePlatform.NeoGeo, "Neo Geo（合金弹头）",
        [
            new("up", "上", 4, Key.Up, Key.W),
            new("down", "下", 5, Key.Down, Key.S),
            new("left", "左", 6, Key.Left, Key.A),
            new("right", "右", 7, Key.Right, Key.D),
            new("a", "A", 0, Key.Z, Key.G),
            new("b", "B", 8, Key.X, Key.H),
            new("c", "C", 1, Key.C, Key.J),
            new("d", "D", 9, Key.V, Key.K),
            new("select", "投币", 2, Key.RightShift, Key.R),
            new("start", "开始", 3, Key.Enter, Key.T),
        ]),
    ];

    private static readonly Dictionary<GamePlatform, PlatformDefinition> ByPlatform =
        All.ToDictionary(definition => definition.Platform);

    public static PlatformDefinition Get(GamePlatform platform) => ByPlatform[platform];

    public static string StorageKey(GamePlatform platform) => platform switch
    {
        GamePlatform.Fc => "fc",
        GamePlatform.Md => "md",
        GamePlatform.Arcade => "arcade",
        GamePlatform.NeoGeo => "neogeo",
        _ => throw new ArgumentOutOfRangeException(nameof(platform)),
    };

    public static bool TryParseStorageKey(string? value, out GamePlatform platform)
    {
        platform = value?.ToLowerInvariant() switch
        {
            "fc" => GamePlatform.Fc,
            "md" => GamePlatform.Md,
            "arcade" => GamePlatform.Arcade,
            "neogeo" => GamePlatform.NeoGeo,
            _ => default,
        };
        return value is not null && value.ToLowerInvariant() is "fc" or "md" or "arcade" or "neogeo";
    }
}

internal static class KeyNames
{
    public static string Format(Key key) => key switch
    {
        Key.Up => "↑",
        Key.Down => "↓",
        Key.Left => "←",
        Key.Right => "→",
        Key.LeftShift => "左 Shift",
        Key.RightShift => "右 Shift",
        Key.LeftCtrl => "左 Ctrl",
        Key.RightCtrl => "右 Ctrl",
        Key.LeftAlt => "左 Alt",
        Key.RightAlt => "右 Alt",
        Key.Space => "空格",
        Key.Enter => "Enter",
        Key.Back => "Backspace",
        Key.Escape => "Esc",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.D0 => "0",
        Key.D1 => "1",
        Key.D2 => "2",
        Key.D3 => "3",
        Key.D4 => "4",
        Key.D5 => "5",
        Key.D6 => "6",
        Key.D7 => "7",
        Key.D8 => "8",
        Key.D9 => "9",
        _ => key.ToString(),
    };
}

internal sealed class KeyBindings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private sealed class Stored
    {
        public int Version { get; set; } = 1;
        public string ActiveProfile { get; set; } = "auto";
        public Dictionary<string, StoredProfile> Profiles { get; set; } = new();
    }

    private sealed class StoredProfile
    {
        public Dictionary<string, int> Gamepad { get; set; } = new();
        public Dictionary<string, string> First { get; set; } = new();
        public Dictionary<string, string> Second { get; set; } = new();
    }

    private readonly Dictionary<GamePlatform, Dictionary<string, Key>[]> profiles = new();

    // Physical button indices follow the original SDL-to-libretro layout.
    public static readonly string[] PadNames =
        ["A", "X", "View", "Menu", "↑", "↓", "←", "→", "B", "Y", "LB", "RB", "LT", "RT"];
    private readonly Dictionary<GamePlatform, int[]> padBindings = new();

    public int GetPadButton(GamePlatform platform, int bit) => padBindings[platform][bit];

    public void SetPadButton(GamePlatform platform, int bit, int button)
    {
        var map = padBindings[platform];
        foreach (var action in Platforms.Get(platform).Actions)
            if (map[action.Bit] == button)
                map[action.Bit] = map[bit];
        map[bit] = button;
    }

    public ushort MapPad(GamePlatform platform, ushort input)
    {
        if (input == 0) return 0;
        var map = padBindings[platform];
        ushort output = 0;
        foreach (var action in Platforms.Get(platform).Actions)
            if ((input & (1 << map[action.Bit])) != 0)
                output |= (ushort)(1 << action.Bit);
        return output;
    }

    public GamePlatform? FixedProfile { get; set; }

    private KeyBindings()
    {
        foreach (var definition in Platforms.All)
        {
            var first = new Dictionary<string, Key>();
            var second = new Dictionary<string, Key>();
            foreach (var action in definition.Actions)
            {
                first[action.Id] = action.FirstDefault;
                second[action.Id] = action.SecondDefault;
            }
            profiles[definition.Platform] = [first, second];
            padBindings[definition.Platform] = Enumerable.Range(0, PadNames.Length).ToArray();
        }
    }

    public static KeyBindings Load()
    {
        var result = new KeyBindings();
        try
        {
            if (RewindData.ReadKeyBindings() is not { Length: > 0 } json)
                return result;
            var stored = JsonSerializer.Deserialize<Stored>(json, JsonOptions);
            if (stored is null)
                return result;

            if (!string.Equals(stored.ActiveProfile, "auto", StringComparison.OrdinalIgnoreCase)
                && Platforms.TryParseStorageKey(stored.ActiveProfile, out var fixedProfile))
                result.FixedProfile = fixedProfile;

            foreach (var definition in Platforms.All)
            {
                if (stored.Profiles.TryGetValue(Platforms.StorageKey(definition.Platform), out var storedProfile))
                {
                    foreach (var action in definition.Actions)
                        if (storedProfile.Gamepad?.TryGetValue(action.Id, out var button) == true
                            && button >= 0 && button < PadNames.Length)
                            result.SetPadButton(definition.Platform, action.Bit, button);
                    ApplyStored(result.profiles[definition.Platform][0], definition, storedProfile.First);
                    ApplyStored(result.profiles[definition.Platform][1], definition, storedProfile.Second);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Trace.TraceWarning("Unable to load Rewind key bindings: {0}", error);
        }
        return result;
    }

    private static void ApplyStored(
        Dictionary<string, Key> target, PlatformDefinition definition, Dictionary<string, string> stored)
    {
        var validIds = definition.Actions.Select(action => action.Id).ToHashSet();
        foreach (var (actionId, keyName) in stored)
        {
            if (!validIds.Contains(actionId)
                || !Enum.TryParse<Key>(keyName, ignoreCase: true, out var key)
                || !Enum.IsDefined(typeof(Key), key)
                || key == Key.None)
                continue;
            target[actionId] = key;
        }
    }

    public void Save() => RewindData.SaveKeyBindings(Serialize());

    private string Serialize()
    {
        var stored = new Stored
        {
            ActiveProfile = FixedProfile is { } fixedProfile ? Platforms.StorageKey(fixedProfile) : "auto",
        };
        foreach (var definition in Platforms.All)
        {
            var first = new Dictionary<string, string>();
            var second = new Dictionary<string, string>();
            foreach (var action in definition.Actions)
            {
                first[action.Id] = GetKey(definition.Platform, 0, action).ToString();
                second[action.Id] = GetKey(definition.Platform, 1, action).ToString();
            }
            stored.Profiles[Platforms.StorageKey(definition.Platform)] = new StoredProfile
            {
                First = first,
                Second = second,
                Gamepad = definition.Actions.ToDictionary(a => a.Id, a => GetPadButton(definition.Platform, a.Bit))
            };
        }
        return JsonSerializer.Serialize(stored, JsonOptions);
    }

    public KeyBindings Clone()
    {
        var clone = new KeyBindings { FixedProfile = FixedProfile };
        foreach (var definition in Platforms.All)
        {
            clone.padBindings[definition.Platform] = (int[])padBindings[definition.Platform].Clone();
            clone.profiles[definition.Platform][0] = new Dictionary<string, Key>(profiles[definition.Platform][0]);
            clone.profiles[definition.Platform][1] = new Dictionary<string, Key>(profiles[definition.Platform][1]);
        }
        return clone;
    }

    public GamePlatform ResolveProfile(string? gamePath, string? knownMachine = null)
    {
        if (FixedProfile is { } fixedProfile)
            return fixedProfile;
        if (Platforms.TryParseStorageKey(knownMachine, out var platform))
            return platform;
        if (string.IsNullOrWhiteSpace(gamePath))
            return GamePlatform.Fc;
        return Path.GetExtension(gamePath).ToLowerInvariant() switch
        {
            ".nes" => GamePlatform.Fc,
            ".md" or ".gen" or ".smd" or ".bin" => GamePlatform.Md,
            _ => GamePlatform.Arcade,
        };
    }

    public Key GetKey(GamePlatform platform, int player, BindingAction action) =>
        GetKey(platform, player, action.Id, action);

    public Key GetKey(GamePlatform platform, int player, string actionId)
    {
        var definition = Platforms.Get(platform);
        var action = definition.Actions.First(item => item.Id == actionId);
        return GetKey(platform, player, actionId, action);
    }

    private Key GetKey(GamePlatform platform, int player, string actionId, BindingAction action) =>
        profiles[platform][player].TryGetValue(actionId, out var key)
            ? key
            : player == 0 ? action.FirstDefault : action.SecondDefault;

    public void SetKey(GamePlatform platform, int player, string actionId, Key key)
    {
        var map = profiles[platform][player];
        var previous = GetKey(platform, player, actionId);
        foreach (var action in Platforms.Get(platform).Actions)
        {
            if (action.Id != actionId && GetKey(platform, player, action) == key)
                map[action.Id] = previous;
        }
        map[actionId] = key;
    }

    public void ResetProfile(GamePlatform platform)
    {
        foreach (var action in Platforms.Get(platform).Actions)
        {
            padBindings[platform][action.Bit] = action.Bit;
            profiles[platform][0][action.Id] = action.FirstDefault;
            profiles[platform][1][action.Id] = action.SecondDefault;
        }
    }

    public bool IsBound(GamePlatform platform, Key key)
    {
        foreach (var action in Platforms.Get(platform).Actions)
        {
            if (GetKey(platform, 0, action) == key || GetKey(platform, 1, action) == key)
                return true;
        }
        return false;
    }

    public string Describe(GamePlatform platform, int player)
    {
        var definition = Platforms.Get(platform);
        var keys = definition.Actions.ToDictionary(action => action.Id, action => GetKey(platform, player, action));
        string direction;
        if (keys["up"] == Key.Up && keys["down"] == Key.Down
            && keys["left"] == Key.Left && keys["right"] == Key.Right)
            direction = "方向键";
        else if (keys["up"] == Key.W && keys["down"] == Key.S
            && keys["left"] == Key.A && keys["right"] == Key.D)
            direction = "WASD";
        else
            direction = $"上{KeyNames.Format(keys["up"])} 下{KeyNames.Format(keys["down"])} "
                + $"左{KeyNames.Format(keys["left"])} 右{KeyNames.Format(keys["right"])}";

        var parts = new List<string> { direction };
        foreach (var action in definition.Actions)
        {
            if (action.Id is "up" or "down" or "left" or "right")
                continue;
            parts.Add($"{action.Label} {KeyNames.Format(keys[action.Id])}");
        }
        return string.Join(" · ", parts);
    }
}
