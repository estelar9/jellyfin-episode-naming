using System.Buffers.Binary;
using System.Text;

namespace Jellyfin.Plugin.EpisodeNaming;

/// <summary>
/// Écrit un ZIP sans compression directement dans la réponse. La taille totale est connue d'avance
/// (barre de progression), rien n'est écrit sur le disque et les archives de plus de 4 Go sont gérées (ZIP64).
/// </summary>
public static class ZipStream
{
    private const uint Max32 = uint.MaxValue;
    private const ushort Flags = 0x0808; // UTF-8 + descripteur après les données
    private static readonly uint[] Table = BuildTable();

    public sealed record Entry(string Name, string Path, long Size, DateTime Modified)
    {
        internal byte[] NameBytes { get; } = Encoding.UTF8.GetBytes(Name);

        internal bool Big => Size >= Max32;
    }

    public static long TotalSize(IReadOnlyList<Entry> entries)
    {
        long offset = 0;
        long central = 0;
        foreach (var e in entries)
        {
            central += 46 + e.NameBytes.Length + CentralExtra(e, offset);
            offset += 30 + e.NameBytes.Length + (e.Big ? 20 : 0) + e.Size + (e.Big ? 24 : 16);
        }

        return offset + central + (NeedsZip64(entries.Count, offset, central) ? 76 : 0) + 22;
    }

    public static async Task WriteAsync(Stream output, IReadOnlyList<Entry> entries, CancellationToken ct)
    {
        long position = 0;
        var done = new List<(Entry Entry, long Offset, uint Crc)>(entries.Count);
        var buffer = new byte[1 << 20];

        foreach (var e in entries)
        {
            var offset = position;
            var header = new Block()
                .U32(0x04034b50).U16(Version(e.Big)).U16(Flags).U16(0).U32(DosTime(e.Modified)).U32(0)
                .U32(e.Big ? Max32 : 0).U32(e.Big ? Max32 : 0)
                .U16((ushort)e.NameBytes.Length).U16((ushort)(e.Big ? 20 : 0)).Raw(e.NameBytes);
            if (e.Big)
            {
                header.U16(1).U16(16).U64(0).U64(0);
            }

            position += await header.FlushAsync(output, ct).ConfigureAwait(false);

            var crc = Max32;
            var remaining = e.Size;
            var file = new FileStream(e.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using (file.ConfigureAwait(false))
            {
                while (remaining > 0)
                {
                    var read = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), ct).ConfigureAwait(false);
                    if (read == 0)
                    {
                        throw new EndOfStreamException("Fichier raccourci pendant le téléchargement : " + e.Path);
                    }

                    crc = Crc(crc, buffer.AsSpan(0, read));
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    remaining -= read;
                }
            }

            crc = ~crc;
            position += e.Size;
            var descriptor = new Block().U32(0x08074b50).U32(crc);
            _ = e.Big ? descriptor.U64(e.Size).U64(e.Size) : descriptor.U32((uint)e.Size).U32((uint)e.Size);
            position += await descriptor.FlushAsync(output, ct).ConfigureAwait(false);
            done.Add((e, offset, crc));
        }

        var centralStart = position;
        foreach (var (e, offset, crc) in done)
        {
            var extra = CentralExtra(e, offset);
            var farOffset = offset >= Max32;
            var size = e.Big ? Max32 : (uint)e.Size;
            var record = new Block()
                .U32(0x02014b50).U16(Version(extra > 0)).U16(Version(extra > 0)).U16(Flags).U16(0).U32(DosTime(e.Modified)).U32(crc)
                .U32(size).U32(size).U16((ushort)e.NameBytes.Length).U16((ushort)extra)
                .U16(0).U16(0).U16(0).U32(0).U32(farOffset ? Max32 : (uint)offset).Raw(e.NameBytes);
            if (extra > 0)
            {
                record.U16(1).U16((ushort)(extra - 4));
                if (e.Big)
                {
                    record.U64(e.Size).U64(e.Size);
                }

                if (farOffset)
                {
                    record.U64(offset);
                }
            }

            position += await record.FlushAsync(output, ct).ConfigureAwait(false);
        }

        var centralSize = position - centralStart;
        var end = new Block();
        var zip64 = NeedsZip64(done.Count, centralStart, centralSize);
        if (zip64)
        {
            end.U32(0x06064b50).U64(44).U16(45).U16(45).U32(0).U32(0).U64(done.Count).U64(done.Count).U64(centralSize).U64(centralStart)
               .U32(0x07064b50).U32(0).U64(position).U32(1);
        }

        var count = (ushort)Math.Min(done.Count, ushort.MaxValue);
        end.U32(0x06054b50).U16(0).U16(0).U16(count).U16(count)
           .U32((uint)Math.Min(centralSize, Max32)).U32((uint)Math.Min(centralStart, Max32)).U16(0);
        await end.FlushAsync(output, ct).ConfigureAwait(false);
    }

    private static bool NeedsZip64(int count, long centralStart, long centralSize)
        => count >= ushort.MaxValue || centralStart >= Max32 || centralSize >= Max32;

    private static int CentralExtra(Entry e, long offset)
    {
        var data = (e.Big ? 16 : 0) + (offset >= Max32 ? 8 : 0);
        return data == 0 ? 0 : data + 4;
    }

    private static ushort Version(bool zip64) => (ushort)(zip64 ? 45 : 20);

    private static uint DosTime(DateTime t)
    {
        if (t.Year is < 1980 or > 2107)
        {
            t = new DateTime(1980, 1, 1);
        }

        return (uint)(((t.Year - 1980) << 25) | (t.Month << 21) | (t.Day << 16) | (t.Hour << 11) | (t.Minute << 5) | (t.Second / 2));
    }

    // CRC-32 par blocs de 8 octets.
    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        var t = Table;
        while (data.Length >= 8)
        {
            var a = BinaryPrimitives.ReadUInt32LittleEndian(data) ^ crc;
            var b = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            crc = t[1792 + (a & 255)] ^ t[1536 + ((a >> 8) & 255)] ^ t[1280 + ((a >> 16) & 255)] ^ t[1024 + (a >> 24)]
                ^ t[768 + (b & 255)] ^ t[512 + ((b >> 8) & 255)] ^ t[256 + ((b >> 16) & 255)] ^ t[b >> 24];
            data = data[8..];
        }

        foreach (var x in data)
        {
            crc = t[(crc ^ x) & 255] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] BuildTable()
    {
        var t = new uint[2048];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            t[i] = c;
        }

        for (var i = 256; i < 2048; i++)
        {
            t[i] = t[t[i - 256] & 255] ^ (t[i - 256] >> 8);
        }

        return t;
    }

    private sealed class Block
    {
        private readonly MemoryStream _data = new();

        public Block U16(ushort v) => Raw([(byte)v, (byte)(v >> 8)]);

        public Block U32(uint v) => U16((ushort)v).U16((ushort)(v >> 16));

        public Block U64(long v) => U32((uint)v).U32((uint)(v >> 32));

        public Block Raw(ReadOnlySpan<byte> v)
        {
            _data.Write(v);
            return this;
        }

        public async Task<long> FlushAsync(Stream output, CancellationToken ct)
        {
            await output.WriteAsync(_data.GetBuffer().AsMemory(0, (int)_data.Length), ct).ConfigureAwait(false);
            return _data.Length;
        }
    }
}
