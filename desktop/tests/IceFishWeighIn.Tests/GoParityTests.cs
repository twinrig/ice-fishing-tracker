using System.Security.Cryptography;
using IceFishWeighIn.Core.Printing;
using SkiaSharp;

namespace IceFishWeighIn.Tests;

// fixtures/ticket.png was fed to the Go helper's rasterFromPNG (print-helper v1.1.0); these are the
// SHA-256 hashes of the jobs it produced. The C# port must produce the identical bytes.
public class GoParityTests
{
    [Theory]
    [InlineData("QL-800", "564b0fa346b20219d1c0596f8d168e39736b502b768670d82b81c76fc8a2cda4")]
    [InlineData("QL-1060N", "1505f6a89d8119e643da33d89717dd4b843db6ae3b438b003190730f9d4fe7a8")]
    public void SameBytesAsGoHelper(string model, string goSha256)
    {
        using var bmp = SKBitmap.Decode(Path.Combine(AppContext.BaseDirectory, "fixtures", "ticket.png"));
        var m = QlRaster.ResolveModel(model);
        // The Go helper packs QL-1060N at the official 544+696+56 table. The app default is now 56+696+544
        // (hardware-verified); pass that official pack so this parity check stays meaningful.
        var pack = m.Name == "QL-1060N" ? new QlPack(544, false) : new QlPack(Mirror: false); // The Go helper uses unmirrored QL-800 rows; desktop defaults changed in v0.2.15.
        var job = QlRaster.BuildJob(m, TicketRenderer.ToPrintableRows(bmp), pack: pack);
        Assert.Equal(goSha256, Convert.ToHexString(SHA256.HashData(job)).ToLowerInvariant());
    }
}
