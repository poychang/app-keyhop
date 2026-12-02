using Xunit;

namespace KeyHop.Core.Tests;

public sealed class HidReportsTests
{
    [Fact]
    public void KeyboardEncodesModifiersAndSixKeysWithoutAnInBandReportId()
    {
        Assert.Equal(new byte[] { 0x82, 0, 4, 5, 6, 7, 8, 0x52 },
            HidReports.Keyboard(0x82, 4, 5, 6, 7, 8, 0x52));
        Assert.Equal(new byte[8], HidReports.Keyboard());
    }

    [Fact]
    public void KeyboardRejectsOverflowDuplicatesAndModifierUsagesInKeySlots()
    {
        Assert.Throws<ArgumentException>(() => HidReports.Keyboard(0, 4, 5, 6, 7, 8, 9, 10));
        Assert.Throws<ArgumentException>(() => HidReports.Keyboard(0, 4, 4));
        Assert.Throws<ArgumentException>(() => HidReports.Keyboard(0, 0xE1));
        Assert.Throws<ArgumentException>(() => HidReports.Keyboard(0, 0));
    }

    [Fact]
    public void MouseEncodesSignedRelativeMovementWheelAndButtons()
    {
        Assert.Equal(new byte[] { 5, 0x81, 127, 0xFF }, HidReports.Mouse(-127, 127, -1, 5));
        Assert.Equal(new byte[] { 0x18, 0, 0, 0 }, HidReports.Mouse(buttons: 0x18));
        Assert.Equal(new byte[4], HidReports.Mouse());
    }

    [Theory]
    [InlineData(-128, 0, 0, 0)]
    [InlineData(0, 128, 0, 0)]
    [InlineData(0, 0, -128, 0)]
    [InlineData(0, 0, 0, 32)]
    public void MouseRejectsValuesOutsideItsDescriptor(int x, int y, int wheel, byte buttons)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => HidReports.Mouse(x, y, wheel, buttons));
    }

    [Fact]
    public void ReportMapDeclaresThePayloadLengthsAndBalancedCollections()
    {
        ReadOnlySpan<byte> map = HidReports.ReportMap;
        Dictionary<(int Id, int Tag), int> bits = [];
        int size = 0, count = 0, id = 0, collections = 0;
        for (int index = 0; index < map.Length;)
        {
            byte prefix = map[index++];
            int length = (prefix & 3) == 3 ? 4 : prefix & 3;
            Assert.True(index + length <= map.Length);
            int value = 0;
            for (int offset = 0; offset < length; offset++)
                value |= map[index++] << (offset * 8);

            switch (prefix & 0xFC)
            {
                case 0x74: size = value; break;
                case 0x94: count = value; break;
                case 0x84: id = value; break;
                case 0xA0: collections++; break;
                case 0xC0: Assert.True(--collections >= 0); break;
                case 0x80:
                case 0x90:
                    var key = (id, prefix & 0xFC);
                    bits[key] = bits.GetValueOrDefault(key) + size * count;
                    break;
            }
        }
        Assert.Equal(0, collections);
        Assert.Equal(3, bits.Count);
        Assert.Equal(HidReports.Keyboard().Length * 8, bits[(1, 0x80)]);
        Assert.Equal(HidReports.Mouse().Length * 8, bits[(2, 0x80)]);
        Assert.Equal(8, bits[(1, 0x90)]);
    }
}
