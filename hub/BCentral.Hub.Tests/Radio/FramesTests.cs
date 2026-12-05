using BCentral.Hub.Core.Radio.Protocol;
using Xunit;
using static BCentral.Hub.FakeCompanion.CompanionFrames;

namespace BCentral.Hub.Tests.Radio;

// serial.test.ts: hex helpers, serialFrame, extractFrames — the same fixtures.
public sealed class FramesTests
{
    private static readonly byte[] A = [Resp.Ok];
    private static readonly byte[] B = CurrTimeFrame(Epoch);
    private static readonly byte[] Stream = Hex.Concat(FromRadio(A), FromRadio(B));

    [Fact]
    public void Hex_round_trips()
    {
        Assert.Equal(StaffKey, Hex.ToHex(Hex.FromHex(StaffKey)));
        Assert.Equal("000fff", Hex.ToHex([0, 15, 255]));
        Assert.Throws<FormatException>(() => Hex.FromHex("abc"));
        Assert.Throws<FormatException>(() => Hex.FromHex("zz"));
        Assert.Equal("0x05", Hex.Code(5));
        Assert.Equal("0x00", Hex.Code(null));
    }

    [Fact]
    public void Wrap_prefixes_the_marker_and_a_little_endian_length()
    {
        Assert.Equal([0x3c, 3, 0, 1, 2, 3], Frames.Wrap([1, 2, 3]));
        Assert.Equal([0x3c, 0, 0], Frames.Wrap([]));
        Assert.Equal([0x3e, 1, 0, 9], Frames.Wrap([9], Wire.FrameFromRadio));
    }

    [Fact]
    public void Wrap_refuses_a_payload_over_the_firmwares_frame_size()
    {
        Assert.Throws<ArgumentException>(() => Frames.Wrap(new byte[Wire.MaxFrameLength + 1]));
        Assert.Equal(Wire.MaxFrameLength + 3, Frames.Wrap(new byte[Wire.MaxFrameLength]).Length);
    }

    [Fact]
    public void Extract_takes_two_concatenated_frames_out_of_one_chunk()
    {
        var extracted = Frames.Extract(Stream);
        Assert.Equal([A, B], extracted.Frames);
        Assert.Empty(extracted.Rest);
    }

    [Fact]
    public void Extract_reassembles_frames_split_at_every_possible_byte()
    {
        for (var cut = 0; cut <= Stream.Length; cut++)
        {
            var first = Frames.Extract(Stream.AsSpan(0, cut));
            var second = Frames.Extract(Hex.Concat(first.Rest, Stream.AsSpan(cut)));
            Assert.Equal([A, B], [.. first.Frames, .. second.Frames]);
            Assert.Empty(second.Rest);
        }
    }

    [Fact]
    public void Extract_reassembles_a_frame_fed_one_byte_at_a_time()
    {
        byte[] rest = [];
        var frames = new List<byte[]>();
        foreach (var one in Stream)
        {
            var result = Frames.Extract(Hex.Concat(rest, [one]));
            frames.AddRange(result.Frames);
            rest = result.Rest;
        }
        Assert.Equal([A, B], frames);
        Assert.Empty(rest);
    }

    [Fact]
    public void Extract_skips_bytes_before_the_first_marker()
    {
        var extracted = Frames.Extract(Hex.Concat(Text("boot\r\n"), FromRadio(A)));
        Assert.Equal([A], extracted.Frames);
        Assert.Empty(extracted.Rest);
    }

    [Fact]
    public void Extract_keeps_a_partial_header_and_a_partial_body_as_rest()
    {
        Assert.Equal([0x3e], Frames.Extract([0x3e]).Rest);
        Assert.Equal([0x3e, 5], Frames.Extract([0x3e, 5]).Rest);
        var partial = FromRadio(B)[..4];
        var result = Frames.Extract(partial);
        Assert.Empty(result.Frames);
        Assert.Equal(partial, result.Rest);
    }

    [Fact]
    public void Extract_treats_a_marker_followed_by_an_impossible_length_as_noise_and_resyncs()
    {
        var extracted = Frames.Extract(Hex.Concat([0x3e, 0xff, 0xff], FromRadio(A)));
        Assert.Equal([A], extracted.Frames);
    }

    [Fact]
    public void Extract_accepts_an_empty_frame()
    {
        var extracted = Frames.Extract(FromRadio([]));
        Assert.Equal([Array.Empty<byte>()], extracted.Frames);
        Assert.Empty(extracted.Rest);
    }

    [Fact]
    public void Extract_copies_frames_instead_of_aliasing_the_stream()
    {
        var input = FromRadio(B);
        var extracted = Frames.Extract(input);
        Array.Fill(input, (byte)0);
        Assert.Equal(B, extracted.Frames[0]);
    }

    [Fact]
    public void Extract_with_the_other_marker_reads_the_apps_frames()
    {
        var toRadio = Hex.Concat(Frames.Wrap(Payloads.GetTime()), Frames.Wrap(Payloads.DeviceQuery()));
        var extracted = Frames.Extract(toRadio, Wire.FrameToRadio);
        Assert.Equal([Payloads.GetTime(), Payloads.DeviceQuery()], extracted.Frames);
        Assert.Empty(Frames.Extract(toRadio).Frames);
    }

    [Fact]
    public void Codes_at_or_above_0x80_are_pushes()
    {
        Assert.True(Frames.IsPush(Push.MsgWaiting));
        Assert.True(Frames.IsPush(Push.First));
        Assert.False(Frames.IsPush(Resp.ChannelMsgRecvV3));
        Assert.False(Frames.IsPush(0x7f));
    }
}
