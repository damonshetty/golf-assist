using GolfAssist.Core.Rag;

namespace GolfAssist.Tests;

/// <summary>Interface 1.3.1: quote_context never carries phone numbers or email addresses.</summary>
public class InterfaceV131Tests
{
    [Theory]
    [InlineData("To book a tee call Pro Shop on 0191 2851775 option 3", "To book a tee call Pro Shop on [phone removed] option 3")]
    [InlineData("contact the Pro Shop on 0131 441 4030 at the time", "contact the Pro Shop on [phone removed] at the time")]
    [InlineData("Book Online or call us on 01751431525 Book Now", "Book Online or call us on [phone removed] Book Now")]
    [InlineData("Tel: +44 (0)1323 894160", "Tel: [phone removed]")]
    [InlineData("Tel +44 1323 894160.", "Tel [phone removed].")]
    [InlineData("Mobile 07700-900123", "Mobile [phone removed]")]
    [InlineData("Office (01709) 540961", "Office [phone removed]")]
    [InlineData("call 028.9049.1693 today", "call [phone removed] today")]
    [InlineData("Ireland +353 1 234 5678", "Ireland [phone removed]")]
    [InlineData("or email info@cngc.co.uk", "or email [email removed]")]
    [InlineData("email secretary [at] club-golf.co.uk please", "email [email removed] please")]
    [InlineData("Write to bookings(at)club(dot)com", "Write to [email removed]")]
    public void Contact_details_are_redacted(string input, string expected) => Assert.Equal(expected, SnapshotQuoteSource.Redact(input));

    [Theory]
    [InlineData("Winter Weekday 18 holes £30")]
    [InlineData("8-16 People £44.95 | 16+ People £42.95")]
    [InlineData("Visitor bookings will be unavailable during these times | 13:30 - 14:10")]
    [InlineData("Winter (November 1st, 2026 – February 28th, 2027) | Weekdays | Weekends")]
    [InlineData("Updated on 03/11/2026")]
    [InlineData("0-16 People £52")]
    [InlineData("Tour operators £150 minimum of 72 (No exceptions) 2026 2027")]
    [InlineData("Price £1,200.00 for 4 players 2026-11-17")]
    [InlineData("Juniors (Under 18) | £17.50 | £20")]
    public void Prices_times_dates_and_counts_are_untouched(string input) => Assert.Equal(input, SnapshotQuoteSource.Redact(input));

    [Fact]
    public void Quote_context_from_a_page_has_no_phone_or_email_and_says_it_was_redacted()
    {
        const string html = "<html><body><p>To book a tee call Pro Shop on 0191 2851775 option 3 or email info@cngc.co.uk</p>" +
                            "<p>Standard Rates (Nov 2026 - Feb 2027)</p><table><tr><td>Standard Green Fee</td><td>£30/pp</td></tr></table></body></html>";
        var p = SnapshotQuoteSource.Pick(SnapshotQuoteSource.ReadPage(html).Lines, 30m, null)!;
        Assert.Equal("To book a tee call Pro Shop on [phone removed] option 3 or email [email removed] … Standard Rates (Nov 2026 - Feb 2027) … Standard Green Fee | £30/pp", p.Context);
        Assert.Equal("Standard Green Fee | £30/pp", p.Line); // the quote line itself is unchanged
        var e = new AmountEvidence("£30", 30m, 1, null, null, null, p.Line, "found", null, null) { QuoteContext = p.Context };
        Assert.True(e.QuoteContextRedacted);
    }

    // ---------- HTML scraps in quote_context ----------

    [Fact]
    public void Broken_markup_inside_an_attribute_leaves_no_scraps()
    {
        // 19725: target="<em>blank" inside the <a> tag (an editor turned "_blank" into emphasis).
        const string html = "<html><body><p><strong>Things To Know Before You Visit</strong><br />" +
                            "<a href=\"https://docs.example/1\" target=\"<em>blank\">Dress Code</a><br />" +
                            "<a href=\"https://docs.example/2\" target=\"</em>blank\">Local Rules</a></p>" +
                            "<table><tr><td>Weekday visitor</td><td>£40</td></tr></table></body></html>";
        var p = SnapshotQuoteSource.Pick(SnapshotQuoteSource.ReadPage(html).Lines, 40m, null)!;
        Assert.Equal("Things To Know Before You Visit … Dress Code … Local Rules … Weekday visitor | £40", p.Context);
        Assert.DoesNotContain("\"", p.Context);
        Assert.DoesNotContain(">", p.Context);
    }

    [Theory]
    [InlineData("blank\">Local Rules", "Local Rules")]
    [InlineData("Dress Code <a href=\"https://x.test/a\" target=\"_blank", "Dress Code")]
    [InlineData("See target=\"_blank\" Local Rules", "See Local Rules")]
    [InlineData("Winter Weekday 18 holes £30", "Winter Weekday 18 holes £30")]
    [InlineData("Juniors (Under 18) | £17.50 | £20", "Juniors (Under 18) | £17.50 | £20")]
    [InlineData("Pay & Play – 9 holes £10", "Pay & Play – 9 holes £10")]
    public void Markup_scraps_are_removed_and_text_kept(string input, string expected) =>
        Assert.Equal(expected, SnapshotQuoteSource.ScrubMarkup(input));

    // ---------- quote_candidates counts identical repeats ----------

    [Fact]
    public void Identical_tables_count_as_two_occurrences_and_one_distinct_context()
    {
        // 19641: the same green-fee table appears twice (desktop and mobile copies).
        const string table = "<table><tr><td>Weekday Visitor</td><td>£55.00</td></tr></table>";
        var p = SnapshotQuoteSource.Pick(SnapshotQuoteSource.ReadPage("<html><body>" + table + "<p>Book now £1 deposit</p>" + table + "</body></html>").Lines, 55m, null)!;
        Assert.Equal(2, p.Candidates);
        Assert.Equal(1, p.DistinctCandidates);
        Assert.False(p.Ambiguous);
    }
}
