using System.IO.Compression;
using System.Text.Json;
using XRay.Email.Archives;
using XRay.Email.Msg;

namespace XRay.Email.Tests.Archives;

/// <summary>The stores and mailboxes in test_documents. The counts were checked with readpst and Python's mailbox module.</summary>
public sealed class ArchiveCorpusTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Stream OpenFile(string name)
    {
        var path = TestDocuments.RequireFile("email/" + name);
        if (!name.EndsWith(".gz", StringComparison.Ordinal))
        {
            return File.OpenRead(path);
        }

        using var compressed = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        var data = new MemoryStream();
        compressed.CopyTo(data);
        data.Position = 0;
        return data;
    }

    private static MapiMessage Read(PstEntry entry)
    {
        using var stream = entry.Open(Token);
        return entry.Path.EndsWith(".eml", StringComparison.Ordinal) ? MapiMessage.LoadFromEml(stream, Token) : MapiMessage.FromStream(stream, Token);
    }

    [Theory]
    [InlineData("empty.pst", 23, 0)]
    [InlineData("pst/testPST.pst", 23, 7)]
    [InlineData("pst/testPST_variousBodyTypes.pst", 23, 4)]
    [InlineData("pst/dist-list.pst", 23, 3)]
    [InlineData("pst/passworded.pst", 23, 2)]
    [InlineData("pst/Workshop.pst", 23, 11)]
    [InlineData("pst/example-2013.ost.gz", 36, 3)]
    public void Every_item_of_a_store_opens_as_a_message(string name, int version, int count)
    {
        foreach (var format in Enum.GetValues<PstMessageFormat>())
        {
            using var archive = PstArchive.Open(OpenFile(name), false, new PstArchiveOptions { Format = format }, Token);
            var entries = archive.GetEntries(Token).ToList();
            Assert.Equal(version, archive.FormatVersion);
            Assert.Equal(name == "pst/passworded.pst", archive.HasPassword);
            Assert.Equal(count, entries.Count);
            foreach (var entry in entries)
            {
                Assert.Equal(entry.Subject ?? string.Empty, Read(entry).Subject ?? string.Empty);
                Assert.Equal(entry.NodeId, archive.GetEntry(entry.Path, Token)!.NodeId);
            }

            Assert.Empty(archive.Issues);
        }
    }

    [Theory]
    [InlineData(PstMessageFormat.Msg)]
    [InlineData(PstMessageFormat.Eml)]
    public void The_items_are_those_that_Outlook_reads(PstMessageFormat format)
    {
        using var expected = JsonDocument.Parse(File.ReadAllBytes(TestDocuments.RequireFile("email/pst/Workshop.observations.json")));
        using var archive = PstArchive.Open(OpenFile("pst/Workshop.pst"), false, new PstArchiveOptions { Format = format }, Token);
        var entries = archive.Entries.ToList();
        var count = 0;
        foreach (var folder in expected.RootElement.GetProperty("Folders").EnumerateArray())
        {
            foreach (var item in folder.GetProperty("Items").EnumerateArray())
            {
                count++;
                var entry = Assert.Single(entries, entry => entry.Subject == item.GetProperty("Subject").GetString());
                Assert.Contains($"{folder.GetProperty("Name").GetString()}/", entry.Path, StringComparison.Ordinal);
                Assert.Equal(item.GetProperty("Class").GetString(), entry.MessageClass);
                var message = Read(entry);
                Assert.Equal(Words(item.GetProperty("Body").GetString()), Words(message.GetBestTextBody(Token)));

                var attachments = item.GetProperty("Attachments").EnumerateArray().ToList();
                Assert.Equal(attachments.Count, message.Attachments.Count);
                foreach (var (theirs, ours) in attachments.Zip(message.Attachments))
                {
                    if (theirs.GetProperty("Method").GetInt32() == 5)
                    {
                        Assert.Equal(theirs.GetProperty("DisplayName").GetString(), ours.EmbeddedMessage!.Subject);
                    }
                    else
                    {
                        Assert.Equal(theirs.GetProperty("Name").GetString(), ours.Filename);
                        Assert.Equal(theirs.GetProperty("Sha256").GetString(), Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(ours.Data!)));
                    }
                }
            }
        }

        Assert.Equal(entries.Count, count);
    }

    private static string Words(string? text) => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [Theory]
    [InlineData("complex.mbox", 3)]
    [InlineData("headers.mbox", 1)]
    [InlineData("multiline.mbox", 1)]
    [InlineData("multiline2.mbox", 1)]
    [InlineData("quoted.mbox", 1)]
    [InlineData("simple.mbox", 2)]
    [InlineData("single_mail.mbox", 1)]
    [InlineData("testMBOX_complex.mbox", 1)]
    [InlineData("testMBOX_lengthy_x-headers.mbox", 1)]
    [InlineData("mimekit-issue1189.mbox", 4)]
    [InlineData("mimekit-simple.mbox", 3)]
    [InlineData("mimekit-unmunged.mbox", 2)]
    [InlineData("apple-mail.mbox", 1)]
    [InlineData("apple-mail-child.mbox", 1)]
    public void Every_message_of_a_mailbox_is_found(string name, int count)
    {
        var data = File.ReadAllBytes(TestDocuments.RequireFile("email/mbox/" + name));
        Assert.True(MboxArchive.IsMbox(data.AsSpan(0, Math.Min(1024, data.Length))));
        using var archive = MboxArchive.Open(new MemoryStream(data), false, Token);
        var entries = archive.GetEntries(Token).ToList();
        Assert.Equal(count, entries.Count);
        foreach (var entry in entries)
        {
            Assert.Equal(entry.Offset, archive.GetEntry(entry.Path, Token)!.Offset);
            Assert.Equal(entry.Subject ?? string.Empty, MapiMessage.LoadFromEml(entry.Open(Token), Token).Subject ?? string.Empty);
        }
    }

    [Theory]
    [InlineData("pst/dist-list.pst")]
    [InlineData("pst/passworded.pst")]
    [InlineData("pst/testPST_variousBodyTypes.pst")]
    public void A_damaged_store_from_Outlook_fails_cleanly(string name)
    {
        var original = File.ReadAllBytes(TestDocuments.RequireFile("email/" + name));
        var random = new Random(17);
        for (var iteration = 0; iteration < 40; iteration++)
        {
            var data = original.ToArray();
            for (var flip = random.Next(1, 400); flip > 0; flip--)
            {
                data[random.Next(data.Length)] = (byte)random.Next(256);
            }

            PstArchiveTests.ReadEverything(iteration % 5 == 0 ? data[..random.Next(data.Length)] : data);
        }
    }

    [Fact]
    public void Mail_files_are_not_mailboxes()
    {
        var root = TestDocuments.RequireRoot();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "email"), "*.*", SearchOption.AllDirectories).Where(file => file.EndsWith(".msg", StringComparison.Ordinal)))
        {
            using var stream = File.OpenRead(file);
            var start = new byte[1024];
            Assert.False(MboxArchive.IsMbox(start.AsSpan(0, stream.ReadAtLeast(start, start.Length, false))), file);
        }
    }
}
