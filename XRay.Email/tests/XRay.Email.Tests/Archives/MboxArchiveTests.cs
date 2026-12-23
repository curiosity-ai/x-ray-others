using System.Text;
using XRay.Email.Archives;
using XRay.Email.Msg;

namespace XRay.Email.Tests.Archives;

public sealed class MboxArchiveTests
{
    private const string Line = "From ann@example.com Mon Jan  5 09:00:00 2026\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static MboxArchive Open(string text, MboxVariant variant = MboxVariant.Unknown) =>
        MboxArchive.Open(new MemoryStream(Encoding.Latin1.GetBytes(text)), false, new MboxArchiveOptions { Variant = variant }, Token);

    private static string Read(MboxEntry entry)
    {
        using var reader = new StreamReader(entry.Open(Token), Encoding.Latin1);
        return reader.ReadToEnd();
    }

    private static List<string> Messages(string text, MboxVariant variant = MboxVariant.Unknown)
    {
        using var archive = Open(text, variant);
        return archive.Entries.Select(Read).ToList();
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Messages_are_separated_with_both_line_ends(string end)
    {
        var text = $"{Line}Subject: One\nDate: Tue, 6 Jan 2026 10:00:00 +0200\n\nbody 1\n\n{Line}Subject: Two\n\nbody 2\n\n".Replace("\n", end, StringComparison.Ordinal);
        using var archive = Open(text);
        var entries = archive.Entries.ToList();
        Assert.Equal(["One", "Two"], entries.Select(entry => entry.Subject));
        Assert.Equal(new DateTimeOffset(2026, 1, 6, 10, 0, 0, TimeSpan.FromHours(2)), entries[0].Date);
        Assert.Equal(new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero), entries[1].Date);
        Assert.Equal("Subject: Two\n\nbody 2\n".Replace("\n", end, StringComparison.Ordinal), Read(entries[1]));
        Assert.Equal("One [0].eml", entries[0].Path);
        Assert.Equal($"Two [{entries[1].Offset:x}].eml", entries[1].Path);
        Assert.All(entries, entry => Assert.Equal(Read(entry).Length, entry.Length));
        Assert.Equal("Two", archive.GetEntry(entries[1].Path, Token)!.Subject);
        Assert.Null(archive.GetEntry("One [1].eml", Token));
        Assert.Null(archive.GetEntry("Three [0].eml", Token));
    }

    [Fact]
    public void Text_that_starts_with_the_word_is_not_a_new_message()
    {
        Assert.Single(Messages(Line + "Subject: A\n\nHello\n\nFrom Russia with love\n\nFrom now on: no\nFrom here\n"));
        Assert.Single(Messages(Line + "Subject: A\n\nHello\nFrom ann@example.com Mon Jan  5 09:00:00 2026\nplain text\n"));
    }

    [Theory]
    [InlineData("From - Mon Jan  5 09:00:00 2026")]
    [InlineData("From -")]
    [InlineData("From ann@example.com  Mon Jan 5 09:00 2026")]
    [InlineData("From ann@example.com Mon Jan 05 09:00:00 +0100 2026")]
    [InlineData("From \"Ann B\"@example.com Mon Jan  5 09:00:00 CET 2026 remote from host")]
    [InlineData("From ann@example.com Mon, 5 Jan 2026 09:00:00 +0100")]
    [InlineData("From ann@example.com")]
    [InlineData("From MAILER-DAEMON Mon Jan  5 09:00:00 2026")]
    public void Forms_of_the_line_that_are_in_use(string line)
    {
        Assert.Equal(2, Messages($"{line}\nSubject: A\n\na\n\n{line}\nSubject: B\n\nb\n").Count);
        Assert.True(MboxArchive.IsMbox(Encoding.UTF8.GetBytes($"{line}\nReceived: from x\n")));
    }

    [Fact]
    public void The_empty_line_may_be_missing_when_a_header_follows()
    {
        Assert.Equal(["Subject: A\n\na\n", "Subject: B\n\nb\n"], Messages($"{Line}Subject: A\n\na\n{Line}Subject: B\n\nb\n"));
    }

    [Theory]
    [InlineData(MboxVariant.Unknown, ">From a\n>>From b\n>Fro\n")]
    [InlineData(MboxVariant.Mboxcl2, ">From a\n>>From b\n>Fro\n")]
    [InlineData(MboxVariant.Mboxo, "From a\n>>From b\n>Fro\n")]
    [InlineData(MboxVariant.Mboxcl, "From a\n>>From b\n>Fro\n")]
    [InlineData(MboxVariant.Mboxrd, "From a\n>From b\n>Fro\n")]
    public void Marks_are_taken_off_when_the_form_is_known(MboxVariant variant, string expected)
    {
        using var archive = Open($"{Line}Subject: A\n\n>From a\n>>From b\n>Fro\n\n{Line}Subject: B\n\nb\n", variant);
        var entries = archive.Entries.ToList();
        Assert.Equal(2, entries.Count);
        Assert.Equal("Subject: A\n\n" + expected, Read(entries[0]));
        Assert.Equal(expected.Length + 12, entries[0].GetLength(Token));
    }

    [Fact]
    public void Marks_are_found_at_any_place_and_with_any_read_size()
    {
        var random = new Random(4);
        var body = new StringBuilder();
        var expected = new StringBuilder();
        while (body.Length < 200_000)
        {
            var filler = new string('y', random.Next(200)) + "\n";
            var quotes = new string('>', random.Next(4));
            body.Append(filler).Append('>').Append(quotes).Append("From x\n");
            expected.Append(filler).Append(quotes).Append("From x\n");
        }

        using var archive = Open($"{Line}Subject: A\n\n{body}", MboxVariant.Mboxrd);
        using var stream = archive.Entries.Single().Open(Token);
        var read = new MemoryStream();
        var buffer = new byte[5000];
        for (int count; (count = stream.Read(buffer, 0, random.Next(1, buffer.Length))) > 0;)
        {
            read.Write(buffer, 0, count);
        }

        Assert.Equal("Subject: A\n\n" + expected, Encoding.Latin1.GetString(read.ToArray()));
    }

    [Fact]
    public void A_content_length_is_used_only_when_it_leads_to_a_message()
    {
        var inside = $"a\n\n{Line}Subject: quoted\n\nz\n";
        Assert.Equal([$"Content-Length: {inside.Length}\n\n{inside}", "Subject: B\n\nb\n"], Messages($"{Line}Content-Length: {inside.Length}\n\n{inside}\n{Line}Subject: B\n\nb\n", MboxVariant.Mboxcl2));
        foreach (var wrong in new[] { "3", "9999999", "-4", "99999999999999999999" })
        {
            Assert.Equal(2, Messages($"{Line}Content-Length: {wrong}\n\nhello\n\n{Line}Subject: B\n\nb\n").Count);
        }
    }

    [Fact]
    public void A_mark_and_empty_lines_may_come_first_and_the_stream_need_not_start_at_zero()
    {
        var bytes = "junk\uFEFF\r\n\r\n"u8.ToArray().Concat(Encoding.ASCII.GetBytes(Line + "Subject: A\n\na\n")).ToArray();
        Assert.True(MboxArchive.IsMbox(bytes.AsSpan(4)));
        using var archive = MboxArchive.Open(new MemoryStream(bytes) { Position = 4 }, false, Token);
        Assert.Equal("Subject: A\n\na\n", Read(archive.Entries.Single()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("From")]
    [InlineData("From here on, all is text.\nNote: this is not mail.\n")]
    [InlineData("From Monday to Friday: open\nSaturday: closed\n")]
    [InlineData("From: ann@example.com\nSubject: A\n\na\n")]
    [InlineData("Subject: A\n\nFrom ann@example.com Mon Jan  5 09:00:00 2026\nSubject: B\n")]
    [InlineData("From ann@example.com\nHello: there\n")]
    public void Other_text_is_refused(string text)
    {
        Assert.False(MboxArchive.IsMbox(Encoding.UTF8.GetBytes(text)));
        Assert.Throws<MailArchiveException>(() => Open(text));
    }

    [Fact]
    public void Messages_are_found_wherever_they_fall_in_the_window()
    {
        var text = new StringBuilder();
        var random = new Random(8);
        for (var index = 0; index < 400; index++)
        {
            text.Append(Line).Append($"Subject: {index}\n\n").Append('z', random.Next(3000)).Append("\n\n");
        }

        using var archive = Open(text.ToString());
        Assert.Equal(Enumerable.Range(0, 400).Select(index => index.ToString(System.Globalization.CultureInfo.InvariantCulture)), archive.Entries.Select(entry => entry.Subject));
        Assert.All(archive.Entries, entry => Assert.Equal(entry.Subject, archive.GetEntry(entry.Path, Token)!.Subject));
    }

    [Fact]
    public void A_cancelled_token_stops_the_work()
    {
        var cancelled = new CancellationToken(true);
        Assert.ThrowsAny<OperationCanceledException>(() => MboxArchive.Open(new MemoryStream(Encoding.ASCII.GetBytes(Line)), false, cancelled));
        using var archive = Open(Line + "Subject: A\n\na\n");
        Assert.ThrowsAny<OperationCanceledException>(() => archive.GetEntries(cancelled).ToList());
        Assert.ThrowsAny<OperationCanceledException>(() => archive.GetEntry("A [0].eml", cancelled));
        Assert.ThrowsAny<OperationCanceledException>(() => archive.Entries.Single().Open(cancelled));
        using var source = new CancellationTokenSource();
        using var stream = archive.Entries.Single().Open(source.Token);
        source.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => stream.ReadByte());
    }

    [Fact]
    public void Damaged_mailboxes_fail_cleanly()
    {
        var original = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 6).Select(index => $"{Line}Subject: {index}\nContent-Length: 8\n\n>From x\n\n")));
        var random = new Random(3);
        for (var iteration = 0; iteration < 500; iteration++)
        {
            var data = original[..random.Next(original.Length)];
            for (var flip = random.Next(20); flip > 0 && data.Length > 0; flip--)
            {
                data[random.Next(data.Length)] = "\r\n >:From\0\xFF"u8[random.Next(10)];
            }

            try
            {
                using var archive = MboxArchive.Open(new MemoryStream(data), false, new MboxArchiveOptions { Variant = (MboxVariant)(iteration % 5) }, Token);
                foreach (var entry in archive.Entries)
                {
                    _ = MapiMessage.LoadFromEml(entry.Open(Token), Token);
                }
            }
            catch (MailArchiveException)
            {
            }
        }
    }
}
