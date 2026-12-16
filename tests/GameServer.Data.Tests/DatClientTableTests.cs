using System.Buffers.Binary;
using GameServer.Data.Dat;

namespace GameServer.Data.Tests;

public class DatClientTableTests
{
    [Fact]
    public void Exported_column_kinds_and_null_references_survive_DAT_projection()
    {
        var schema = DatSchema.Load("""
            {"tables":[{"name":"Example","columns":[{"name":"Flag","type":"bool"},{"type":"i16"},
              {"name":"Hash","type":"u32"},{"name":"Ratio","type":"f32"},{"name":"Id","type":"string"},
              {"name":"Ref","type":"foreignrow"},{"name":"Local","type":"row"},{"name":"Enum","type":"enumrow"},
              {"name":"Range","type":"i32","interval":true},{"name":"Keys","type":"u16","array":true}]}]}
            """)["Example"];
        using var bytes = new MemoryStream();
        using var w = new BinaryWriter(bytes);
        w.Write(1);
        w.Write(true);
        w.Write((short)-12);
        w.Write(uint.MaxValue);
        w.Write(1.125f);
        w.Write(8L);
        w.Write(0xFEFEFEFEFEFEFEFEUL);
        w.Write(0L);
        w.Write(80600L);
        w.Write(DatFile.Null32);
        w.Write(-7);
        w.Write(12);
        w.Write(2L);
        w.Write(14L);
        w.Write(0xBBBBBBBBBBBBBBBBUL);
        w.Write((ushort)'雪');
        w.Write(0);
        w.Write((ushort)3);
        w.Write(ushort.MaxValue);
        var dat = DatFile.Parse(bytes.ToArray());
        var row = Assert.Single(dat.ReadClientTable(schema));
        Assert.Equal(0, row.Index);
        Assert.False(row.Has("_row"));
        Assert.True(row.Bool("Flag"));
        Assert.Equal(1, row.Int("Flag"));
        Assert.Equal(-12L, row.Get("__col1"));
        Assert.Equal(uint.MaxValue, row.UInt("Hash"));
        Assert.Equal(1.125, row.Real("Ratio"));
        Assert.Equal("雪", row.Text("Id"));
        Assert.Null(row.Get("Ref"));
        Assert.Null(row.Get("Enum"));
        Assert.Equal(80600, row.Int("Local"));
        Assert.Equal([-7, 12], row.Ints("Range"));
        Assert.Equal([3, 65535], row.Ints("Keys"));
        Assert.Equal(dat.ReadRows(schema)[0]["Hash"].Raw, (ulong)row.Long("Hash"));
    }

    [Fact]
    public void Null_64bit_strings_arrays_and_corrupt_high_bits_are_handled_safely()
    {
        var schema = DatSchema.Load("""
            {"tables":[{"name":"Wide","columns":[{"name":"Label","type":"string"},
              {"name":"Ref","type":"foreignrow"},{"name":"Opaque","type":"array","array":true}]}]}
            """)["Wide"];
        using var bytes = new MemoryStream();
        using var w = new BinaryWriter(bytes);
        w.Write(1);
        w.Write(DatFile.Null64); // null string offset
        w.Write(DatFile.Null64); // null foreign row index
        w.Write(DatFile.Null64); // null foreign row second qword
        w.Write(4UL);            // opaque array len = 4
        w.Write(8UL);            // opaque array offset = 8 (within 12-byte variable section)
        w.Write(0xBBBBBBBBBBBBBBBBUL);
        w.Write(0u);
        var dat = DatFile.Parse(bytes.ToArray());
        var row = Assert.Single(dat.ReadClientTable(schema));
        Assert.Null(row.Get("Label"));
        Assert.Null(row.Get("Ref"));
        Assert.Empty(row.Ints("Opaque"));

        // Corrupt high bits in a non-null foreign row must fail with DatFormatException, not truncate silently.
        byte[] bad = bytes.ToArray();
        BinaryPrimitives.WriteUInt64LittleEndian(bad.AsSpan(4 + 8), 0x0000_0001_0000_0005UL);
        Assert.Throws<DatFormatException>(() => DatFile.Parse(bad).ReadClientTable(schema));
    }
}
