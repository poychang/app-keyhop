namespace KeyHop.Core;

// Both shortcuts are Ctrl+Alt plus a function key; only the keys are configurable so the combination stays hard to hit by accident.
public readonly record struct ShortcutSettings(int ToggleFunctionKey, int ReturnFunctionKey)
{
    public const int MinimumFunctionKey = 1;
    public const int MaximumFunctionKey = 12;
    private const int FunctionKeyBase = 0x6F;

    public static ShortcutSettings Default { get; } = new(9, 10);

    public int ToggleVirtualKey => FunctionKeyBase + ToggleFunctionKey;
    public int ReturnVirtualKey => FunctionKeyBase + ReturnFunctionKey;
    public string ToggleText => Describe(ToggleFunctionKey);
    public string ReturnText => Describe(ReturnFunctionKey);

    public static string Describe(int functionKey) => $"Ctrl+Alt+F{functionKey}";

    public string? Validate()
    {
        if (!IsFunctionKey(ToggleFunctionKey) || !IsFunctionKey(ReturnFunctionKey))
            return $"快捷鍵須為 F{MinimumFunctionKey} 到 F{MaximumFunctionKey}。";
        if (ToggleFunctionKey == ReturnFunctionKey)
            return "切換與返回不能使用同一個快捷鍵。";
        return null;
    }

    private static bool IsFunctionKey(int key) => key is >= MinimumFunctionKey and <= MaximumFunctionKey;
}
