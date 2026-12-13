using System.Text;

namespace Hil.Core;

/// <summary>
/// Minimal ASAM MDF 4.10 writer (sorted, single data group, uncompressed). Layout:
/// ID → HD → FH(+MD) → DG → CG → CN(time, master) → CN(values...) → DT.
/// All channels are 8-byte little-endian IEEE 754 doubles; names and units are TX blocks.
/// Output opens in asammdf, CANape, ControlDesk-compatible MDF viewers and the hilkit analyzer.
/// </summary>
public static class Mdf4Writer
{
    sealed class Block(string id, int linkCount, byte[] data)
    {
        public string Id { get; } = id;
        public long[] Links { get; } = new long[linkCount];
        public byte[] Data { get; } = data;
        public long Address { get; set; }
        public long Length => 24 + Links.Length * 8L + Data.Length;
    }

    public static byte[] Write(RecordingData recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        int n = recording.Channels.Count;
        if (recording.Values.Length != n || recording.Values.Any(v => v.Length != recording.Time.Length))
            throw new ArgumentException("Channel arrays must match the time vector.");
        var blocks = new List<Block>();
        Block Add(Block b) { blocks.Add(b); return b; }

        // Header and mandatory file history.
        long startNs = (long)(recording.StartUtc.ToUniversalTime() - DateTime.UnixEpoch).TotalMilliseconds * 1_000_000;
        var hdData = new byte[32];
        BitConverter.GetBytes((ulong)Math.Max(0, startNs)).CopyTo(hdData, 0);
        hdData[12] = 0; // time flags: UTC
        var hd = Add(new Block("##HD", 6, hdData));
        var fhData = new byte[16];
        BitConverter.GetBytes((ulong)Math.Max(0, startNs)).CopyTo(fhData, 0);
        var fh = Add(new Block("##FH", 2, fhData));
        var fhComment = Add(new Block("##MD", 0, Text(
            "<FHcomment xmlns=\"http://www.asam.net/mdf/v4\"><TX>Recorded by Global Scalar HIL Testing Setup</TX>" +
            "<tool_id>GlobalScalarHIL</tool_id><tool_vendor>Global Scalar</tool_vendor><tool_version>1.0</tool_version></FHcomment>")));
        var dg = Add(new Block("##DG", 4, new byte[8]));
        int recordBytes = 8 * (n + 1);
        var cgData = new byte[32];
        BitConverter.GetBytes((ulong)recording.Time.Length).CopyTo(cgData, 8);  // cycle count
        BitConverter.GetBytes((uint)recordBytes).CopyTo(cgData, 24);            // data bytes
        var cg = Add(new Block("##CG", 6, cgData));
        var cgName = Add(new Block("##TX", 0, Text("Recorder")));

        var channels = new List<(Block Cn, Block Name, Block Unit)>();
        channels.Add(Channel(Add, "time", "s", master: true, byteOffset: 0));
        for (int i = 0; i < n; i++)
            channels.Add(Channel(Add, recording.Channels[i].Path, recording.Channels[i].Unit, master: false, byteOffset: 8 * (i + 1)));

        var records = new byte[(long)recordBytes * recording.Time.Length];
        for (int r = 0; r < recording.Time.Length; r++)
        {
            int at = r * recordBytes;
            BitConverter.GetBytes(recording.Time[r]).CopyTo(records, at);
            for (int c = 0; c < n; c++) BitConverter.GetBytes(recording.Values[c][r]).CopyTo(records, at + 8 * (c + 1));
        }
        var dt = Add(new Block("##DT", 0, records));

        // Assign addresses (8-byte aligned), then links.
        long address = 64;
        foreach (var b in blocks) { b.Address = address; address += Align(b.Length); }
        hd.Links[0] = dg.Address; hd.Links[1] = fh.Address;
        fh.Links[1] = fhComment.Address;
        dg.Links[1] = cg.Address; dg.Links[2] = dt.Address;
        cg.Links[1] = channels[0].Cn.Address; cg.Links[2] = cgName.Address;
        for (int i = 0; i < channels.Count; i++)
        {
            var (cn, name, unit) = channels[i];
            if (i + 1 < channels.Count) cn.Links[0] = channels[i + 1].Cn.Address;   // cn_cn_next
            cn.Links[2] = name.Address;                                               // cn_tx_name
            cn.Links[6] = unit.Address;                                               // cn_md_unit
        }

        using var stream = new MemoryStream();
        stream.Write(IdBlock());
        foreach (var b in blocks)
        {
            var header = new byte[24];
            Encoding.ASCII.GetBytes(b.Id).CopyTo(header, 0);
            BitConverter.GetBytes((ulong)b.Length).CopyTo(header, 8);
            BitConverter.GetBytes((ulong)b.Links.Length).CopyTo(header, 16);
            stream.Write(header);
            foreach (var link in b.Links) stream.Write(BitConverter.GetBytes(link));
            stream.Write(b.Data);
            long pad = Align(b.Length) - b.Length;
            for (long i = 0; i < pad; i++) stream.WriteByte(0);
        }
        return stream.ToArray();
    }

    static (Block Cn, Block Name, Block Unit) Channel(Func<Block, Block> add, string name, string unit, bool master, int byteOffset)
    {
        var data = new byte[72];
        data[0] = (byte)(master ? 2 : 0);   // cn_type: 2 = master, 0 = fixed-length value
        data[1] = (byte)(master ? 1 : 0);   // cn_sync_type: 1 = time
        data[2] = 4;                        // cn_data_type: IEEE 754 float, little endian
        BitConverter.GetBytes((uint)byteOffset).CopyTo(data, 4);
        BitConverter.GetBytes(64u).CopyTo(data, 8);   // cn_bit_count
        var cn = add(new Block("##CN", 8, data));
        return (cn, add(new Block("##TX", 0, Text(name))), add(new Block("##TX", 0, Text(unit))));
    }

    static byte[] Text(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        var data = new byte[bytes.Length + 1];
        bytes.CopyTo(data, 0);
        return data;
    }

    static long Align(long length) => (length + 7) / 8 * 8;

    static byte[] IdBlock()
    {
        var id = new byte[64];
        Encoding.ASCII.GetBytes("MDF     ").CopyTo(id, 0);
        Encoding.ASCII.GetBytes("4.10    ").CopyTo(id, 8);
        Encoding.ASCII.GetBytes("GS_HIL  ").CopyTo(id, 16);
        BitConverter.GetBytes((ushort)410).CopyTo(id, 28);
        return id;
    }
}
