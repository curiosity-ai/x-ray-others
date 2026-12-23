using System.Globalization;
using System.Security.Cryptography;
using XRay.Email.Archives;
using XRay.Email.Cfb;
using XRay.Email.Msg;

namespace XRay.Email.Tests.Archives;

public sealed class PstArchiveTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<int, int> Forms()
    {
        var data = new TheoryData<int, int>();
        foreach (var kind in Enum.GetValues<PstKind>())
        {
            for (var crypt = 0; crypt < 3; crypt++)
            {
                data.Add((int)kind, crypt);
            }
        }

        return data;
    }

    private static byte[] Noise(int length)
    {
        var data = new byte[length];
        new Random(5).NextBytes(data);
        return data;
    }

    private static TestFolder[] Sample() =>
    [
        new("Inbox",
        [
            new("Hello", "First body") { Recipients = ["ann@example.com", "bob@example.com"], Categories = ["Blue", "Käse"] },
            new("Re: Hello", new string('x', 40_000)) { Attachments = [new("small.txt", "abc"u8.ToArray()), new("large.bin", Noise(300_000))] },
            new("Outer") { Embedded = new TestMessage("Inner", "Inner body") { Attachments = [new("in.txt", "deep"u8.ToArray())] } },
        ],
        new TestFolder("Pro/jects", [new("a/b: c?", "x")])),
        new("Deleted Items", [new("Gone")]),
        new("Contacts", [new("Ann Example", "", "IPM.Contact")]),
        new("Working", [new("Internal")]) { Hidden = true },
        new("Found", [new("Seen")]) { IsSearch = true },
    ];

    private static byte[] ReadAll(MailArchiveEntry entry)
    {
        using var stream = entry.Open(Token);
        var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public void Every_form_of_the_format_is_read(int kind, int crypt)
    {
        var data = PstWriter.Write((PstKind)kind, crypt, Sample());
        Assert.True(PstArchive.IsPst(data));
        using var archive = PstArchive.Open(new MemoryStream(data), leaveOpen: false, Token);
        var entries = archive.GetEntries(Token).ToList();

        Assert.Equal("Test store", archive.DisplayName);
        Assert.Equal(kind != (int)PstKind.Large, archive.HasPassword);
        Assert.Empty(archive.Issues);
        Assert.Equal(["Contacts", "Deleted Items", "Inbox", "Inbox", "Inbox", "Inbox/Pro_jects"], entries.Select(entry => entry.Path[..entry.Path.LastIndexOf('/')]).Order(StringComparer.Ordinal));
        Assert.All(entries, entry => Assert.Equal(new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero), entry.Date));

        var first = MapiMessage.FromStream(new MemoryStream(ReadAll(entries.Single(entry => entry.Subject == "Hello"))), Token);
        Assert.Equal("Hello", first.Subject);
        Assert.Equal("First body", first.Body);
        Assert.Equal(["ann@example.com", "bob@example.com"], first.Recipients.Select(recipient => recipient.EmailAddress));
        var second = MapiMessage.FromStream(new MemoryStream(ReadAll(entries.Single(entry => entry.Subject == "Re: Hello"))), Token);
        Assert.Equal(40_000, second.Body!.Length);
        Assert.Equal(["small.txt", "large.bin"], second.Attachments.Select(attachment => attachment.Filename));
        Assert.Equal(Noise(300_000), second.Attachments[1].Data);
        var outer = MapiMessage.FromStream(new MemoryStream(ReadAll(entries.Single(entry => entry.Subject == "Outer"))), Token);
        var inner = Assert.Single(outer.Attachments).EmbeddedMessage!;
        Assert.Equal("Inner body", inner.Body);
        Assert.Equal("deep"u8.ToArray(), Assert.Single(inner.Attachments).Data);
        Assert.Equal("IPM.Contact", entries.Single(entry => entry.Path.StartsWith("Contacts/", StringComparison.Ordinal)).MessageClass);
        Assert.Contains("a_b_ c_", entries.Single(entry => entry.Path.Contains("Pro_jects", StringComparison.Ordinal)).Path, StringComparison.Ordinal);
    }

    [Fact]
    public void Hidden_folders_are_an_option_and_search_folders_are_never_read()
    {
        var data = PstWriter.Write(PstKind.Unicode, 1, Sample());
        using var archive = PstArchive.Open(new MemoryStream(data), false, new PstArchiveOptions { IncludeHiddenFolders = true }, Token);
        Assert.Contains(archive.Entries, entry => entry.Subject == "Internal");
        Assert.DoesNotContain(archive.Entries, entry => entry.Subject == "Seen");
    }

    [Theory]
    [InlineData(PstMessageFormat.Msg)]
    [InlineData(PstMessageFormat.Eml)]
    public void Bytes_and_paths_do_not_depend_on_the_open_the_order_or_the_culture(PstMessageFormat format)
    {
        var data = PstWriter.Write(PstKind.Unicode, 1, Sample());
        var options = new PstArchiveOptions { Format = format };
        Dictionary<string, string> Read(bool backwards)
        {
            using var archive = PstArchive.Open(new MemoryStream(data), false, options, Token);
            var paths = archive.Entries.Select(entry => entry.Path);
            return (backwards ? paths.Reverse() : paths).ToDictionary(path => path, path => Convert.ToHexString(SHA256.HashData(ReadAll(archive.GetEntry(path, Token)!))));
        }

        var expected = Read(false);
        var culture = CultureInfo.CurrentCulture;
        try
        {
            // Made here, because the tests may run without the data of the real ones
            var other = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            other.NumberFormat.NegativeSign = "~";
            other.NumberFormat.NumberGroupSeparator = " ";
            other.DateTimeFormat.Calendar = new GregorianCalendar(GregorianCalendarTypes.Localized);
            other.DateTimeFormat.TimeSeparator = ".";
            other.DateTimeFormat.DateSeparator = "-";
            other.DateTimeFormat.AbbreviatedDayNames = ["a", "b", "c", "d", "e", "f", "g"];
            other.DateTimeFormat.AbbreviatedMonthNames = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", ""];
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = other;
            Assert.Equal(expected.OrderBy(pair => pair.Key, StringComparer.Ordinal), Read(true).OrderBy(pair => pair.Key, StringComparer.Ordinal));
        }
        finally
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = culture;
        }
    }

    [Fact]
    public void An_eml_entry_holds_the_attachments_and_other_items_stay_msg()
    {
        var data = PstWriter.Write(PstKind.Unicode, 1, Sample());
        using var archive = PstArchive.Open(new MemoryStream(data), false, new PstArchiveOptions { Format = PstMessageFormat.Eml }, Token);
        var message = MapiMessage.LoadFromEml(ReadAll(archive.Entries.Single(entry => entry.Subject == "Re: Hello")), Token);
        Assert.Equal(Noise(300_000), message.Attachments.Single(attachment => attachment.Filename == "large.bin").Data);
        Assert.EndsWith(".msg", archive.Entries.Single(entry => entry.MessageClass == "IPM.Contact").Path, StringComparison.Ordinal);
    }

    [Fact]
    public void The_length_and_seeking_agree_with_the_bytes()
    {
        var data = PstWriter.Write(PstKind.Ansi, 2, Sample());
        using var archive = PstArchive.Open(new MemoryStream(data), false, Token);
        foreach (var entry in archive.Entries)
        {
            var bytes = ReadAll(entry);
            Assert.Equal(bytes.Length, entry.GetLength(Token));
            using var stream = entry.Open(Token);
            Assert.Equal(bytes.Length, stream.Length);
            var random = new Random(1);
            for (var index = 0; index < 50; index++)
            {
                var start = random.Next(bytes.Length);
                var part = new byte[Math.Min(random.Next(1, 5000), bytes.Length - start)];
                stream.Position = start;
                stream.ReadExactly(part);
                Assert.True(part.AsSpan().SequenceEqual(bytes.AsSpan(start, part.Length)));
            }
        }
    }

    [Fact]
    public void Entries_can_be_read_by_several_threads()
    {
        var data = PstWriter.Write(PstKind.Large, 1, Sample());
        using var archive = PstArchive.Open(new MemoryStream(data), false, Token);
        var expected = archive.Entries.ToDictionary(entry => entry.Path, ReadAll);
        Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = Token }, index =>
        {
            var (path, bytes) = expected.ElementAt(index % expected.Count);
            Assert.Equal(bytes, ReadAll(archive.GetEntry(path, Token)!));
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Trees_of_more_levels_are_read(int kind)
    {
        var data = PstWriter.Write((PstKind)kind, 1, new TestFolder("Many", Enumerable.Range(0, 6000).Select(index => new TestMessage($"Message {index}"))));
        using var archive = PstArchive.Open(new MemoryStream(data), false, Token);
        var entries = archive.Entries.ToList();
        Assert.Equal(6000, entries.Select(entry => entry.Path).Distinct().Count());
        Assert.Equal(Enumerable.Range(0, 6000).Select(index => $"Message {index}"), entries.Select(entry => entry.Subject));
        Assert.Equal("Message 4321", archive.GetEntry(entries[4321].Path, Token)!.Subject);
        Assert.Empty(archive.Issues);
    }

    [Fact]
    public void A_path_that_is_not_in_the_store_gives_nothing()
    {
        using var archive = PstArchive.Open(new MemoryStream(PstWriter.Write(PstKind.Unicode, 1, Sample())), false, Token);
        var path = archive.Entries.First().Path;
        Assert.Null(archive.GetEntry("x" + path, Token));
        Assert.Null(archive.GetEntry("nothing", Token));
        Assert.Null(archive.GetEntry("Inbox/nothing [ffffffff].msg", Token));
        Assert.Null(archive.GetEntry("Inbox/nothing [122].msg", Token));
    }

    [Fact]
    public void A_cancelled_token_stops_the_work()
    {
        var cancelled = new CancellationToken(true);
        var data = PstWriter.Write(PstKind.Unicode, 1, Sample());
        Assert.ThrowsAny<OperationCanceledException>(() => PstArchive.Open(new MemoryStream(data), false, cancelled));
        using var archive = PstArchive.Open(new MemoryStream(data), false, Token);
        Assert.ThrowsAny<OperationCanceledException>(() => archive.GetEntries(cancelled).ToList());
        var entry = archive.Entries.First();
        Assert.ThrowsAny<OperationCanceledException>(() => archive.GetEntry(entry.Path, cancelled));
        Assert.ThrowsAny<OperationCanceledException>(() => entry.Open(cancelled));
        Assert.ThrowsAny<OperationCanceledException>(() => entry.GetLength(cancelled));
        using var source = new CancellationTokenSource();
        using var stream = entry.Open(source.Token);
        source.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => stream.CopyTo(Stream.Null));
    }

    [Fact]
    public void The_stream_stays_open_when_asked()
    {
        var stream = new MemoryStream(PstWriter.Write(PstKind.Unicode, 1, Sample()));
        PstArchive.Open(stream, leaveOpen: true, Token).Dispose();
        Assert.True(stream.CanRead);
        stream.Position = 0;
        PstArchive.Open(stream, leaveOpen: false, Token).Dispose();
        Assert.False(stream.CanRead);
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public void A_damaged_store_fails_cleanly(int kind, int crypt)
    {
        var original = PstWriter.Write((PstKind)kind, crypt, Sample());
        var iterations = Iterations(60);
        var random = new Random((kind * 10) + crypt);
        for (var iteration = 0; iteration < iterations; iteration++)
        {
            var data = original.ToArray();
            if (iteration % 4 == 0)
            {
                data = data[..random.Next(data.Length)];
            }
            else
            {
                // Mostly where the structures are
                for (var flip = random.Next(1, 24); flip > 0; flip--)
                {
                    var start = random.Next(3) switch { 0 => 0, 1 => 0x5000, _ => Math.Max(0, data.Length - 0x6000) };
                    data[Math.Min(data.Length - 1, start + random.Next(start == 0 ? 600 : 0x6000))] = (byte)random.Next(256);
                }
            }

            ReadEverything(data);
        }
    }

    // The checks of each block would hide most of the readers from the test above
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Damage_inside_a_valid_block_fails_cleanly(int seed)
    {
        var random = new Random(seed);
        for (var iteration = 0; iteration < Iterations(150); iteration++)
        {
            var data = PstWriter.WriteDamaged(PstKind.Unicode, random, Sample());
            ReadEverything(data);
        }
    }

    private static int Iterations(int usual) => int.TryParse(Environment.GetEnvironmentVariable("XRAY_EMAIL_MUTATIONS"), out var configured) ? configured : usual;

    internal static void ReadEverything(byte[] data)
    {
        try
        {
            using var archive = PstArchive.Open(new MemoryStream(data), false, Token);
            foreach (var entry in archive.GetEntries(Token))
            {
                try
                {
                    _ = ReadAll(entry);
                }
                catch (MailArchiveException)
                {
                }
            }
        }
        catch (MailArchiveException)
        {
        }
    }

    [Fact]
    public void A_damaged_message_does_not_stop_the_others()
    {
        var data = PstWriter.Write(PstKind.Unicode, 0, new TestFolder("Inbox", [new("One", "the first body"), new("Two", "the second body"), new("Three", "the third body")]));
        var place = data.AsSpan().IndexOf(System.Text.Encoding.Unicode.GetBytes("the second body"));
        data.AsSpan(data.AsSpan(0, place).LastIndexOf(new byte[] { 0xEC, 0xBC }) - 2, 12).Clear(); // the start of its heap
        using var archive = PstArchive.Open(new MemoryStream(data), false, Token);
        var read = new List<string?>();
        foreach (var entry in archive.Entries)
        {
            try
            {
                ReadAll(entry);
                read.Add(entry.Subject);
            }
            catch (MailArchiveException)
            {
            }
        }

        Assert.Equal(["One", "Three"], read);
        Assert.NotEmpty(archive.Issues);
    }

    [Fact]
    public void A_wrong_checksum_is_reported_and_the_content_kept()
    {
        var data = PstWriter.Write(PstKind.Unicode, 0, new TestFolder("Inbox", [new("One", "the first body")]));
        data[data.AsSpan().IndexOf(System.Text.Encoding.Unicode.GetBytes("the first body"))] = (byte)'T';
        using var archive = PstArchive.Open(new MemoryStream(data), false, Token);
        Assert.Equal("The first body", MapiMessage.FromStream(new MemoryStream(ReadAll(archive.Entries.Single())), Token).Body);
        Assert.Contains("checksum", Assert.Single(archive.Issues).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Other_files_are_refused()
    {
        Assert.False(PstArchive.IsPst("!BDN"u8));
        Assert.False(PstArchive.IsPst("From a@b.c"u8));
        Assert.Throws<MailArchiveException>(() => PstArchive.Open(new MemoryStream(new byte[2000]), false, Token));
        Assert.Throws<MailArchiveException>(() => PstArchive.Open(new MemoryStream(), false, Token));
    }

    [Fact]
    public void Writing_a_compound_file_as_a_stream_gives_the_same_bytes()
    {
        var root = new CfbStorage("Root Entry");
        var random = new Random(9);
        foreach (var size in new[] { 0, 1, 63, 64, 4095, 4096, 4097, 100_000 })
        {
            root.AddStream(new CfbStream("s" + size, Noise(size)));
        }

        var document = new CfbDocument(root);
        var bytes = CfbWriter.ToBytes(document, Token);
        using var stream = CfbWriter.OpenRead(document, Token);
        var part = new MemoryStream();
        var buffer = new byte[777];
        for (int read; (read = stream.Read(buffer, 0, random.Next(1, buffer.Length))) > 0;)
        {
            part.Write(buffer, 0, read);
        }

        Assert.Equal(bytes, part.ToArray());
    }
}
