using NAPS2.Pdf;
using NAPS2.Sdk.Tests;
using Xunit;

namespace NAPS2.Lib.Tests.ImportExport;

public class PdfDestinationTests : ContextualTests
{
    [Fact]
    public async Task LockedBeforeExportCanCancelWithoutWriting()
    {
        var path = P("busy.pdf");
        File.WriteAllText(path, "old");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var destination = new PdfDestination((_, _) => null);
            Assert.Null(await destination.WriteAsync(path, _ => throw new Exception("unexpected export")));
        }
        Assert.Equal("old", File.ReadAllText(path));
    }

    [Fact]
    public async Task LateFailureCanSaveElsewhereWithoutRepeatingExport()
    {
        var original = P("original.pdf");
        var other = P("other.pdf");
        File.WriteAllText(original, "old");
        var destination = new PdfDestination((_, _) => other);
        int exports = 0;
        var saved = await destination.WriteAsync(original, async temp =>
        {
            exports++;
            await File.WriteAllTextAsync(temp, "completed");
            return true;
        }, commit: (temp, path) =>
        {
            if (path == original) throw new IOException("Sharing violation", unchecked((int)0x80070020));
            File.Move(temp, path);
            return true;
        });
        Assert.Equal(other, saved);
        Assert.Equal(1, exports);
        Assert.Equal("old", File.ReadAllText(original));
        Assert.Equal("completed", File.ReadAllText(other));
    }
}
