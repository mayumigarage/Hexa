using Hexa.Native;
using Windows.System;

namespace Hexa.Services;

/// <summary>ホットキーの表示名 ("Ctrl+Alt+E" など)。</summary>
public static class HotkeyText
{
    public static string Format(Hotkey hotkey) => Format(hotkey.Modifiers, hotkey.Key);

    public static string Format(uint modifiers, uint key)
    {
        var parts = new List<string>();
        if ((modifiers & Win32.MOD_WIN) != 0) parts.Add("Win");
        if ((modifiers & Win32.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((modifiers & Win32.MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & Win32.MOD_SHIFT) != 0) parts.Add("Shift");
        parts.Add(KeyName(key));
        return string.Join("+", parts);
    }

    static string KeyName(uint key)
    {
        var vk = (VirtualKey)key;
        switch (vk)
        {
            case VirtualKey.MiddleButton: return "マウス中ボタン";
            case VirtualKey.XButton1: return "マウス戻るボタン";
            case VirtualKey.XButton2: return "マウス進むボタン";
            case VirtualKey.Left: return "←";
            case VirtualKey.Right: return "→";
            case VirtualKey.Up: return "↑";
            case VirtualKey.Down: return "↓";
        }
        if (vk is >= VirtualKey.F1 and <= VirtualKey.F24) return vk.ToString();
        if (vk is >= VirtualKey.NumberPad0 and <= VirtualKey.NumberPad9) return $"Num {key - (uint)VirtualKey.NumberPad0}";
        char c = (char)(Win32.MapVirtualKey(key, Win32.MAPVK_VK_TO_CHAR) & 0xFFFF);
        return c > ' ' ? char.ToUpperInvariant(c).ToString() : vk.ToString();
    }
}
