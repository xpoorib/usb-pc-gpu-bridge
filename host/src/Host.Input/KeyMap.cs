namespace UsbPcGpuBridge.Input;

/// <summary>Android KeyEvent keycodes → Windows virtual-key codes.</summary>
public static class KeyMap
{
    private static readonly Dictionary<int, ushort> Map = Build();

    private static Dictionary<int, ushort> Build()
    {
        var m = new Dictionary<int, ushort>();
        for (int i = 0; i <= 9; i++) m[7 + i] = (ushort)(0x30 + i);          // KEYCODE_0..9 → '0'..'9'
        for (int i = 0; i < 26; i++) m[29 + i] = (ushort)(0x41 + i);         // KEYCODE_A..Z → 'A'..'Z'
        for (int i = 0; i < 12; i++) m[131 + i] = (ushort)(0x70 + i);        // F1..F12
        m[19] = 0x26; m[20] = 0x28; m[21] = 0x25; m[22] = 0x27;               // DPAD up/down/left/right → arrows
        m[23] = 0x0D; m[66] = 0x0D; m[160] = 0x0D;                            // DPAD_CENTER / ENTER / NUMPAD_ENTER
        m[62] = 0x20;  m[61] = 0x09;  m[67] = 0x08; m[112] = 0x2E;            // space, tab, backspace(DEL), FORWARD_DEL
        m[111] = 0x1B; m[4] = 0x1B;                                           // ESCAPE, BACK → Esc
        m[59] = 0xA0; m[60] = 0xA1; m[113] = 0xA2; m[114] = 0xA3;             // shifts, ctrls
        m[57] = 0xA4; m[58] = 0xA5; m[117] = 0x5B; m[118] = 0x5C;             // alts, meta
        m[115] = 0x14; m[116] = 0x91; m[143] = 0x90;                          // caps, scroll, num lock
        m[122] = 0x24; m[123] = 0x23; m[92] = 0x21; m[93] = 0x22; m[124] = 0x2D; // home end pgup pgdn insert
        m[55] = 0xBC; m[56] = 0xBE; m[76] = 0xBF; m[74] = 0xBA; m[75] = 0xDE;  // , . / ; '
        m[71] = 0xDB; m[72] = 0xDD; m[73] = 0xDC; m[68] = 0xC0;               // [ ] \ `
        m[69] = 0xBD; m[70] = 0xBB;                                           // - =
        for (int i = 0; i <= 9; i++) m[144 + i] = (ushort)(0x60 + i);         // NUMPAD_0..9
        m[120] = 0x2C; m[121] = 0x13;                                         // SYSRQ (PrtSc), BREAK (Pause)
        m[24] = 0xAF; m[25] = 0xAE; m[164] = 0xAD;                            // volume up/down/mute
        m[85] = 0xB3; m[87] = 0xB0; m[88] = 0xB1;                             // media play/pause, next, prev
        return m;
    }

    public static ushort? ToVirtualKey(int androidKeyCode) => Map.TryGetValue(androidKeyCode, out var vk) ? vk : null;

    /// <summary>Keys that need KEYEVENTF_EXTENDEDKEY when injected.</summary>
    public static bool IsExtended(ushort vk) => vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28
        or 0x2D or 0x2E or 0xA3 or 0xA5 or 0x5B or 0x5C or 0x90 or 0x2C;
}
