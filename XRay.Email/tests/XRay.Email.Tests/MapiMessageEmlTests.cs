using System.Text;
using XRay.Email.Msg;
using Xunit;

namespace XRay.Email.Tests;

public sealed class MapiMessageEmlTests
{
    [Fact]
    public void LoadFromEmlParsesPlainTextHeadersAndBody()
    {
        var eml = """
From: Alice <alice@example.com>
To: Bob <bob@example.com>
Subject: Plain
Message-ID: <plain@example.com>
Date: Tue, 02 Jan 2024 03:04:05 +0000
Content-Type: text/plain; charset=utf-8

Hello from EML.
"""u8.ToArray();

        var message = MapiMessage.LoadFromEml(eml, TestContext.Current.CancellationToken);

        Assert.Equal("Plain", message.Subject);
        Assert.Equal("alice@example.com", message.SenderEmailAddress);
        Assert.Equal("Alice", message.SenderName);
        Assert.Equal("<plain@example.com>", message.InternetMessageId);
        Assert.Equal("Hello from EML.", message.Body?.Trim());
        Assert.Single(message.Recipients);
        Assert.Equal("bob@example.com", message.Recipients[0].EmailAddress);
    }

    [Fact]
    public void LoadFromEmlHandlesFoldedHeadersAndBase64Text()
    {
        var body = Convert.ToBase64String(Encoding.UTF8.GetBytes("Base64 body"));
        var eml = $"""
From: Alice <alice@example.com>
To: Bob <bob@example.com>,
 Carol <carol@example.com>
Subject: Folded
Content-Type: text/plain; charset=utf-8
Content-Transfer-Encoding: base64

{body}
""";

        var message = MapiMessage.LoadFromEml(Encoding.ASCII.GetBytes(eml.Replace("\n", "\r\n", StringComparison.Ordinal)), TestContext.Current.CancellationToken);

        Assert.Equal("Folded", message.Subject);
        Assert.Equal("Base64 body", message.Body);
        Assert.Equal(2, message.Recipients.Count);
        Assert.Equal("carol@example.com", message.Recipients[1].EmailAddress);
    }

    [Fact]
    public void LoadFromEmlHandlesMultipartRelatedInlineAttachment()
    {
        var imagePayload = Convert.ToBase64String("png"u8.ToArray());
        var eml = $"""
From: Alice <alice@example.com>
To: Bob <bob@example.com>
Subject: Inline
MIME-Version: 1.0
Content-Type: multipart/related; boundary="outer"

--outer
Content-Type: text/html; charset=utf-8
Content-Transfer-Encoding: quoted-printable

<html><body><img src=3D"cid:inline-1"></body></html>
--outer
Content-Type: image/png; name="inline.png"
Content-Transfer-Encoding: base64
Content-Disposition: inline; filename="inline.png"
Content-ID: <inline-1>

{imagePayload}
--outer--
""";

        var message = MapiMessage.LoadFromEml(Encoding.ASCII.GetBytes(eml.Replace("\n", "\r\n", StringComparison.Ordinal)), TestContext.Current.CancellationToken);

        Assert.Contains("cid:inline-1", message.HtmlBody);
        var attachment = Assert.Single(message.Attachments);
        Assert.Equal("inline.png", attachment.Filename);
        Assert.Equal("inline-1", attachment.ContentId);
        Assert.Equal("image/png", attachment.MimeType);
        Assert.Equal("png"u8.ToArray(), attachment.Data);
    }

    [Fact]
    public void SaveToEmlRoundTripsBodiesAndAttachments()
    {
        var message = MapiMessage.Create("RoundTrip", "Plain body");
        message.SenderName = "Alice";
        message.SenderEmailAddress = "alice@example.com";
        message.AddRecipient("bob@example.com", "Bob");
        message.HtmlBody = "<p>Plain body</p>";
        message.AddAttachment("note.txt", "abc"u8.ToArray(), "text/plain");
        message.Attachments.Add(new MapiAttachment
        {
            Filename = "inline.png",
            MimeType = "image/png",
            ContentId = "cid-1",
            Data = "img"u8.ToArray(),
        });

        var reloaded = MapiMessage.LoadFromEml(message.SaveToEml(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);

        Assert.Equal("RoundTrip", reloaded.Subject);
        Assert.Equal("alice@example.com", reloaded.SenderEmailAddress);
        Assert.Equal("Plain body", reloaded.Body);
        Assert.Equal("<p>Plain body</p>", reloaded.HtmlBody);
        Assert.Equal(2, reloaded.Attachments.Count);
        Assert.Contains(reloaded.Attachments, item => item.Filename == "note.txt" && item.Data.SequenceEqual("abc"u8.ToArray()));
        Assert.Contains(reloaded.Attachments, item => item.ContentId == "cid-1" && item.Data.SequenceEqual("img"u8.ToArray()));
    }

    [Fact]
    public void CanLoadAndSaveEmlUsingStreams()
    {
        var eml = """
From: Alice <alice@example.com>
To: Bob <bob@example.com>
Subject: Stream EML
Content-Type: text/plain; charset=utf-8

Hello stream.
"""u8.ToArray();

        using var input = new MemoryStream(eml);
        var message = MapiMessage.LoadFromEml(input, TestContext.Current.CancellationToken);

        Assert.Equal("Stream EML", message.Subject);

        using var output = new MemoryStream();
        message.SaveToEml(output, TestContext.Current.CancellationToken);
        output.Position = 0;

        var roundTripped = MapiMessage.LoadFromEml(output, TestContext.Current.CancellationToken);
        Assert.Equal("Stream EML", roundTripped.Subject);
        Assert.Equal("Hello stream.", roundTripped.Body?.Trim());
    }

    [Fact]
    public void LoadFromEmlHandlesQuotedPrintableHtml()
    {
        var eml = """
From: Alice <alice@example.com>
To: Bob <bob@example.com>
Subject: Html
MIME-Version: 1.0
Content-Type: text/html; charset=utf-8
Content-Transfer-Encoding: quoted-printable

<p>line=20one</p>
"""u8.ToArray();

        var message = MapiMessage.LoadFromEml(eml, TestContext.Current.CancellationToken);

        Assert.Equal("<p>line one</p>", message.HtmlBody);
        Assert.True(string.IsNullOrEmpty(message.Body));
    }

    [Fact]
    public void Eml_carries_the_html_that_an_rtf_body_encapsulates()
    {
        var message = TestMessages.WithRtf("{\\rtf1\\ansi\\fromhtml1 {\\*\\htmltag64 <p>}one {\\*\\htmltag84 <b>}two{\\*\\htmltag92 </b>}{\\*\\htmltag72 </p>}}");
        message.Body = "one two";

        var reloaded = TestMessages.ThroughEml(TestMessages.ThroughMsg(message));

        Assert.Equal("one two", reloaded.Body);
        Assert.Equal("<p>one <b>two</b></p>", reloaded.HtmlBody);
    }

    [Fact]
    public void Eml_of_a_message_with_only_an_rtf_body_is_not_empty()
    {
        var reloaded = TestMessages.ThroughEml(TestMessages.WithRtf("{\\rtf1\\ansi plain {\\b bold}\\par}"));

        Assert.True(string.IsNullOrEmpty(reloaded.Body));
        Assert.Contains("font-weight:bold", reloaded.HtmlBody);
        Assert.Equal("plain bold", reloaded.GetBestTextBody(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Eml_of_rtf_that_wraps_plain_text_stays_plain_text()
    {
        const string Rtf = "{\\rtf1\\ansi\\fromtext \\fs20 from rtf\\par}";
        var alone = TestMessages.ThroughEml(TestMessages.WithRtf(Rtf));
        Assert.Equal("from rtf", alone.Body);
        Assert.Null(alone.HtmlBody);

        var both = TestMessages.WithRtf(Rtf);
        both.Body = "stored text";
        both = TestMessages.ThroughEml(both);
        Assert.Equal("stored text", both.Body);
        Assert.Null(both.HtmlBody);
    }

    [Fact]
    public void Eml_date_is_the_sent_time_and_the_delivery_time_only_without_one()
    {
        var message = TestMessages.Basic();
        message.MessageDeliveryTime = new DateTime(2024, 3, 6, 1, 2, 3, DateTimeKind.Utc);
        Assert.Contains("\r\nDate: Tue, 05 Mar 2024 14:40:00 +0000\r\n", Eml(message));

        message.ClientSubmitTime = null;
        Assert.Contains("\r\nDate: Wed, 06 Mar 2024 01:02:03 +0000\r\n", Eml(message));
    }

    [Fact]
    public void Eml_date_is_the_original_header_when_the_message_stores_no_time()
    {
        var message = TestMessages.Basic();
        message.ClientSubmitTime = null;
        message.SubmitTime = null;
        message.MessageDeliveryTime = null;
        Assert.DoesNotContain("\r\nDate:", Eml(message));

        message.TransportMessageHeaders = "Date: Tue, 5 Mar 2024 15:40:00 +0100\r\nX-Other: 1\r\n";
        Assert.Contains("\r\nDate: Tue, 05 Mar 2024 15:40:00 +0100\r\n", Eml(message));

        message.TransportMessageHeaders = "Date: not a date\r\n";
        Assert.DoesNotContain("\r\nDate:", Eml(message));
    }

    [Fact]
    public void Eml_carries_the_original_headers_except_those_it_writes_itself()
    {
        var message = TestMessages.Basic();
        message.InternetMessageId = "<property@example.com>";
        message.AddAttachment("a.bin", [1, 2, 3]);
        message.TransportMessageHeaders =
            "Microsoft Mail Internet Headers Version 2.0\r\n" +
            "Received: from b.example.com by c.example.com;\r\n\tTue, 5 Mar 2024 15:40:02 +0100\r\n" +
            "Received: from a.example.com by b.example.com; Tue, 5 Mar 2024 15:40:01 +0100\r\n" +
            "From: Someone Else <else@example.com>\r\n" +
            "Subject: Old subject\r\n" +
            "Date: Tue, 5 Mar 2024 15:40:00 +0100\r\n" +
            "Message-ID: <header@example.com>\r\n" +
            "In-Reply-To: <parent@example.com>\r\n" +
            "Reply-To: replies@example.com\r\n" +
            "X-Bad\u0001: dropped\0 control\r\n" +
            "MIME-Version: 1.0\r\n" +
            "Content-Type: multipart/alternative; boundary=\"old\"\r\n" +
            "Content-Transfer-Encoding: base64\r\n" +
            "Content-Length: 12\r\n" +
            "Lines: 3\r\n" +
            "\r\n--old\r\nContent-Type: text/plain\r\nX-Part: not a message header\r\n";

        var eml = Eml(message);
        var head = eml[..eml.IndexOf("\r\n\r\n", StringComparison.Ordinal)].Replace("\r\n\t", "\t", StringComparison.Ordinal);
        var names = head.Split("\r\n").Where(line => line[0] != ' ').Select(line => line[..line.IndexOf(':')]).ToArray();

        Assert.Equal(["Received", "Received", "In-Reply-To", "Reply-To", "X-Bad", "MIME-Version", "Subject", "From", "To", "Date", "Message-ID", "Content-Type"], names);
        Assert.StartsWith("Received: from b.example.com", eml);
        Assert.Contains("\r\nSubject: Subject\r\n", eml);
        Assert.Contains("<property@example.com>", head);
        Assert.Contains("\r\nDate: Tue, 05 Mar 2024 15:40:00 +0100\r\n", eml);
        Assert.DoesNotContain("old", head);

        // The original Date goes when the message was given another sent time.
        message.ClientSubmitTime = new DateTime(2024, 3, 5, 14, 41, 0, DateTimeKind.Utc);
        Assert.Contains("\r\nDate: Tue, 05 Mar 2024 14:41:00 +0000\r\n", Eml(message));

        // Written again from the reloaded EML, nothing is repeated.
        Assert.Equal(names.Length, Eml(TestMessages.ThroughEml(message)).Split("\r\n\r\n")[0].Replace("\r\n\t", "\t", StringComparison.Ordinal).Split("\r\n").Count(line => line[0] != ' '));
    }

    [Fact]
    public void Long_header_folded_with_tabs_is_folded_again()
    {
        var message = TestMessages.Basic();
        message.TransportMessageHeaders = "References: " + string.Join("\r\n\t", Enumerable.Range(0, 40).Select(i => $"<message-{i:000}-0123456789@example.com>")) + "\r\n";

        Assert.All(Eml(message).Split("\r\n"), line => Assert.True(line.Length <= 78, line));
    }

    private static string Eml(MapiMessage message) => Encoding.UTF8.GetString(message.SaveToEml(TestContext.Current.CancellationToken));
}
