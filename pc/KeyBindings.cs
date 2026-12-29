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
        Key.None => "未绑定",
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

internal readonly record struct InputBinding(Key Key, int Pad = -1, int Button = -1)
{
    public static InputBinding Gamepad(int pad, int button) => new(Key.None, pad, button);

    public string Label => Pad < 0 ? KeyNames.Format(Key) : $"手柄{Pad + 1} · {KeyBindings.PadNames[Button]}";
    public override string ToString() => Pad < 0 ? Key.ToString() : $"Pad{Pad + 1}:{Button}";
}

[Flags]
internal enum Shortcut : ushort
{
    Save = 1 << 12, Load = 1 << 13, FastForward = 1 << 14, Rewind = 1 << 15,
    All = Save | Load | FastForward | Rewind
}

internal sealed class KeyBindings
{
    // Bits 12..15 of the first input word are reserved for local commands.
    public const int ShortcutGroup = 2;
    public static readonly BindingAction[] Shortcuts =
    [
        new("save", "即时存档", 12, Key.F5, Key.None),
        new("load", "即时读档", 13, Key.F8, Key.None),
        new("fast", "快进（按住 3 倍速）", 14, Key.Tab, Key.None),
        new("rewind", "后退（按住倒带）", 15, Key.Back, Key.None)
    ];

    public static BindingAction[] Actions(GamePlatform platform, int group) =>
        group == ShortcutGroup ? Shortcuts : Platforms.Get(platform).Actions;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private sealed class Stored
    {
        public int Version { get; set; } = 2;
        public string ActiveProfile { get; set; } = "auto";
        public Dictionary<string, StoredProfile> Profiles { get; set; } = new();
    }

    private sealed class StoredProfile
    {
        // Legacy profiles held a shared, simultaneous pad mapping.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, int>? Gamepad { get; set; }
        public Dictionary<string, string> First { get; set; } = new();
        public Dictionary<string, string> Shortcuts { get; set; } = new();
        public Dictionary<string, string> Second { get; set; } = new();
    }

    private readonly Dictionary<GamePlatform, Dictionary<string, InputBinding>[]> profiles = new();

    // Physical button indices follow the original SDL-to-libretro layout.
    public static readonly string[] PadNames =
        ["A", "X", "View", "Menu", "↑", "↓", "←", "→", "B", "Y", "LB", "RB", "LT", "RT"];

    public ushort MapPad(GamePlatform platform, int player, (ushort First, ushort Second) input)
    {
        if (input == (0, 0)) return 0;
        var map = profiles[platform][player];
        ushort output = 0;
        foreach (var action in Actions(platform, player))
        {
            var binding = map[action.Id];
            if (binding.Pad < 0) continue;
            var buttons = binding.Pad == 0 ? input.First : input.Second;
            if ((buttons & (1 << binding.Button)) != 0)
                output |= (ushort)(1 << action.Bit);
        }
        return output;
    }

    public GamePlatform? FixedProfile { get; set; }

    private KeyBindings()
    {
        foreach (var definition in Platforms.All)
        {
            var first = new Dictionary<string, InputBinding>();
            var second = new Dictionary<string, InputBinding>();
            foreach (var action in definition.Actions)
            {
                first[action.Id] = new(action.FirstDefault);
                second[action.Id] = new(action.SecondDefault);
            }
            profiles[definition.Platform] = [first, second,
                Shortcuts.ToDictionary(a => a.Id, a => new InputBinding(a.FirstDefault))];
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
                    ApplyStored(result.profiles[definition.Platform][0], storedProfile.First);
                    ApplyStored(result.profiles[definition.Platform][1], storedProfile.Second);
                    var groups = result.profiles[definition.Platform];
                    var shortcuts = groups[ShortcutGroup];
                    ApplyStored(shortcuts, storedProfile.Shortcuts, allowUnbound: true);
                    // Preserve custom controls in profiles created before shortcuts existed.
                    foreach (var action in Shortcuts)
                    {
                        var binding = shortcuts[action.Id];
                        if (groups[0].ContainsValue(binding) || groups[1].ContainsValue(binding))
                            shortcuts[action.Id] = new InputBinding(Key.None);
                    }
                    // Keep explicitly remapped legacy buttons when the keyboard still has its default.
                    if (stored.Version == 1 && storedProfile.Gamepad is { } legacy)
                    {
                        foreach (var action in definition.Actions)
                        {
                            if (!legacy.TryGetValue(action.Id, out var bit) || bit == action.Bit
                                || bit < 0 || bit >= PadNames.Length) continue;
                            for (int player = 0; player < 2; player++)
                            {
                                var map = result.profiles[definition.Platform][player];
                                if (map[action.Id].Key == (player == 0 ? action.FirstDefault : action.SecondDefault))
                                    map[action.Id] = InputBinding.Gamepad(player, bit);
                            }
                        }
                    }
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
        Dictionary<string, InputBinding> target, Dictionary<string, string> stored, bool allowUnbound = false)
    {
        foreach (var (actionId, keyName) in stored)
        {
            if (!target.ContainsKey(actionId) || string.IsNullOrEmpty(keyName)) continue;
            if (keyName.StartsWith("Pad1:", StringComparison.Ordinal) || keyName.StartsWith("Pad2:", StringComparison.Ordinal))
            {
                if (int.TryParse(keyName.AsSpan(5), out var bit) && bit >= 0 && bit < PadNames.Length)
                    target[actionId] = InputBinding.Gamepad(keyName[3] - '1', bit);
            }
            else if (Enum.TryParse<Key>(keyName, ignoreCase: true, out var key)
                && Enum.IsDefined(key) && (key != Key.None || allowUnbound))
                target[actionId] = new(key);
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
                first[action.Id] = GetBinding(definition.Platform, 0, action.Id).ToString();
                second[action.Id] = GetBinding(definition.Platform, 1, action.Id).ToString();
            }
            stored.Profiles[Platforms.StorageKey(definition.Platform)] = new StoredProfile
            {
                First = first,
                Shortcuts = Shortcuts.ToDictionary(a => a.Id,
                    a => GetBinding(definition.Platform, ShortcutGroup, a.Id).ToString()),
                Second = second
            };
        }
        return JsonSerializer.Serialize(stored, JsonOptions);
    }

    public KeyBindings Clone()
    {
        var clone = new KeyBindings { FixedProfile = FixedProfile };
        foreach (var definition in Platforms.All)
        {
            clone.profiles[definition.Platform][ShortcutGroup] = new(profiles[definition.Platform][ShortcutGroup]);
            clone.profiles[definition.Platform][0] = new Dictionary<string, InputBinding>(profiles[definition.Platform][0]);
            clone.profiles[definition.Platform][1] = new Dictionary<string, InputBinding>(profiles[definition.Platform][1]);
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

    public InputBinding GetBinding(GamePlatform platform, int player, string actionId) =>
        profiles[platform][player][actionId];

    public bool SetBinding(GamePlatform platform, int player, string actionId, InputBinding binding)
    {
        var map = profiles[platform][player];
        var groups = profiles[platform];
        if (player == ShortcutGroup
            ? groups[0].ContainsValue(binding) || groups[1].ContainsValue(binding)
            : groups[ShortcutGroup].ContainsValue(binding))
            return false;
        foreach (var action in Actions(platform, player))
            if (action.Id != actionId && map[action.Id] == binding)
                map[action.Id] = map[actionId];
        map[actionId] = binding;
        return true;
    }

    public void ResetProfile(GamePlatform platform)
    {
        foreach (var action in Shortcuts)
            profiles[platform][ShortcutGroup][action.Id] = new(action.FirstDefault);
        foreach (var action in Platforms.Get(platform).Actions)
        {
            profiles[platform][0][action.Id] = new(action.FirstDefault);
            profiles[platform][1][action.Id] = new(action.SecondDefault);
        }
    }

    public bool IsBound(GamePlatform platform, Key key)
    {
        var binding = new InputBinding(key);
        var groups = profiles[platform];
        return groups[0].ContainsValue(binding) || groups[1].ContainsValue(binding)
            || groups[ShortcutGroup].ContainsValue(binding);
    }

    public string Describe(GamePlatform platform, int player)
    {
        var definition = Platforms.Get(platform);
        var keys = definition.Actions.ToDictionary(action => action.Id, action => GetBinding(platform, player, action.Id));
        string direction;
        if (keys["up"].Key == Key.Up && keys["down"].Key == Key.Down
            && keys["left"].Key == Key.Left && keys["right"].Key == Key.Right)
            direction = "方向键";
        else if (keys["up"].Key == Key.W && keys["down"].Key == Key.S
            && keys["left"].Key == Key.A && keys["right"].Key == Key.D)
            direction = "WASD";
        else
            direction = $"上{keys["up"].Label} 下{keys["down"].Label} "
                + $"左{keys["left"].Label} 右{keys["right"].Label}";

        var parts = new List<string> { direction };
        foreach (var action in definition.Actions)
        {
            if (action.Id is "up" or "down" or "left" or "right")
                continue;
            parts.Add($"{action.Label} {keys[action.Id].Label}");
        }
        return string.Join(" · ", parts);
    }
}
