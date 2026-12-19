using StickFlash.Core;
using Xunit;

namespace StickFlash.Core.Tests;

// Ported from Tests/StickFlashCoreTests/BoardLayoutTests.swift and ServerStepsTests.swift.
public class BoardLayoutTests
{
    /// <summary>Sockets and memory slots from the makers' specifications; a misread photo shows up here.</summary>
    [Theory]
    [InlineData("H13SAE-MF", 1, 4)] [InlineData("X10DRL-i", 2, 8)] [InlineData("X10DRi-T + X10DRi", 2, 16)] [InlineData("X10SLD-F", 1, 4)]
    [InlineData("X10SLL-F", 1, 4)] [InlineData("X10SLM-F", 1, 4)] [InlineData("X10SRL-F", 1, 8)] [InlineData("X10SRi-F", 1, 8)]
    [InlineData("X11DPL-i", 2, 8)] [InlineData("X11DPi-NT", 2, 16)] [InlineData("X11SSL-F", 1, 4)] [InlineData("X9DRi-F", 2, 16)]
    [InlineData("X9SCM-F", 1, 4)] [InlineData("X9SRi-F", 1, 8)] [InlineData("B650D4U-2L2T-BCM", 1, 4)] [InlineData("E3C242D4U2-2T", 1, 4)]
    [InlineData("TRX40D8-2N2T", 1, 8)] [InlineData("X470D4U2-2T", 1, 4)] [InlineData("X570D4U", 1, 4)] [InlineData("X570D4U-2L2T", 1, 4)]
    [InlineData("Z690D4ID-2T-G5-X550", 1, 4)] [InlineData("WRX90 WS EVO", 1, 8)] [InlineData("MC13-LE3", 1, 4)]
    [InlineData("MZ33-AR1 rev 3.x", 1, 24)] [InlineData("D3051GB2N-10G", 1, 4)]
    public void MatchesTheSpec(string board, int sockets, int memory)
    {
        var l = BoardLayout.Of(board);
        Assert.NotNull(l);
        Assert.Equal(sockets, l!.Sockets);
        Assert.Equal(memory, l.MemorySlots);
        Assert.All(l.Parts, p => Assert.True(p.X >= 0 && p.Y >= 0 && p.X + p.W <= 1.001 && p.Y + p.H <= 1.001));
    }

    [Fact]
    public void EveryLayoutParses()
    {
        Assert.Equal(BoardLayout.Text.Count, BoardLayout.All.Count);
        Assert.Null(BoardLayout.Of("X99 UNKNOWN"));
    }

    [Fact]
    public void SplitsStepsFromNotes()
    {
        var (steps, notes) = ServerSteps.Parse("Title\nBoard  BIOS 3.6\n\n1. Plug in.\n2. Press F11.\n   Legacy: no UEFI.\n3. Flash.\n\nOnly flashes once.");
        Assert.Equal(new[] { "Plug in.", "Press F11. Legacy: no UEFI.", "Flash." }, steps);
        Assert.Equal(new[] { "Only flashes once." }, notes);
    }
}
