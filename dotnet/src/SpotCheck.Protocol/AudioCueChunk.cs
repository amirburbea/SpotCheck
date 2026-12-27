using System.Buffers.Binary;

namespace SpotCheck.Protocol;

[Flags]
public enum AudioCueChunkFlags : byte
{
    None = 0,
    FinalChunk = 0x01,
}

/// <summary>
/// Binary Opus audio chunk (MessageType 204, S-&gt;C).
/// Body layout: [cueId: u32 LE][chunkIndex: u16 LE][flags: u8][opusPayload...]
/// </summary>
public sealed class AudioCueChunk
{
    public const int HeaderSize = 7;

    public uint CueId { get; init; }
    public ushort ChunkIndex { get; init; }
    public AudioCueChunkFlags Flags { get; init; }
    public required byte[] OpusPayload { get; init; }

    public bool IsFinal => this.Flags.HasFlag(AudioCueChunkFlags.FinalChunk);

    public static int EncodeFrame(AudioCueChunk chunk, Span<byte> destination)
    {
        int totalSize = 1 + HeaderSize + chunk.OpusPayload.Length;
        if (destination.Length < totalSize)
        {
            throw new ArgumentException($"Destination buffer must be at least {totalSize} bytes.", nameof(destination));
        }

        destination[0] = (byte)MessageType.AudioCueChunk;
        Span<byte> body = destination[1..];

        BinaryPrimitives.WriteUInt32LittleEndian(body[0..4], chunk.CueId);
        BinaryPrimitives.WriteUInt16LittleEndian(body[4..6], chunk.ChunkIndex);
        body[6] = (byte)chunk.Flags;
        chunk.OpusPayload.CopyTo(body[HeaderSize..]);

        return totalSize;
    }

    public static AudioCueChunk DecodeBody(ReadOnlySpan<byte> body)
    {
        if (body.Length < HeaderSize)
        {
            throw new FormatException($"AudioCueChunk body too short: {body.Length} bytes.");
        }

        uint cueId = BinaryPrimitives.ReadUInt32LittleEndian(body[0..4]);
        ushort chunkIndex = BinaryPrimitives.ReadUInt16LittleEndian(body[4..6]);
        AudioCueChunkFlags flags = (AudioCueChunkFlags)body[6];
        byte[] payload = body[HeaderSize..].ToArray();

        return new AudioCueChunk
        {
            CueId = cueId,
            ChunkIndex = chunkIndex,
            Flags = flags,
            OpusPayload = payload,
        };
    }
}
