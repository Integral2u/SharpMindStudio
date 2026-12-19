using System.Runtime.InteropServices;

namespace SharpMind.Arcade;

/// <summary>Small XInput bridge so the app needs no extra controller package.</summary>
internal static class XInput
{
    public const ushort DPadUp = 0x0001;
    public const ushort DPadDown = 0x0002;
    public const ushort DPadLeft = 0x0004;
    public const ushort DPadRight = 0x0008;
    public const ushort Start = 0x0010;
    public const ushort Back = 0x0020;
    public const ushort LeftShoulder = 0x0100;
    public const ushort RightShoulder = 0x0200;
    public const ushort A = 0x1000;
    public const ushort B = 0x2000;
    public const ushort X = 0x4000;
    public const ushort Y = 0x8000;

    [StructLayout(LayoutKind.Sequential)]
    public struct XInputGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XInputState
    {
        public uint PacketNumber;
        public XInputGamepad Gamepad;
    }

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetState(uint dwUserIndex, out XInputState state);

    /// <summary>True when any of the four XInput slots is connected.</summary>
    public static bool TryGetState(out XInputState state)
    {
        for (uint index = 0; index < 4; index++)
        {
            try
            {
                if (XInputGetState(index, out state) == 0) return true;
            }
            catch (DllNotFoundException)
            {
                state = default;
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                state = default;
                return false;
            }
        }

        state = default;
        return false;
    }
}
