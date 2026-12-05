using System.Text;
using OriHosts.Init;

namespace OriHosts.Core.Tests;

public class AgentSectionTests
{
    private const string Body = "## Running the apps\n\nRun `orihosts agent` first.";
    private const string NewBody = "## Running the apps\n\nRun `orihosts agent` before anything else.";
    private const string Notes = "# Shop\n\nBuild with dotnet build.\n";

    [Fact]
    public void A_missing_file_is_created_with_the_section_alone()
    {
        AgentSectionEdit edit = AgentSection.Apply(null, Body, force: false);

        Assert.Equal(AgentSectionResult.Created, edit.Result);
        Assert.StartsWith($"<!-- orihosts:begin sha={AgentSection.Sha(Body)} -->", edit.Text, StringComparison.Ordinal);
        Assert.EndsWith("<!-- orihosts:end -->" + Environment.NewLine, edit.Text, StringComparison.Ordinal);
        Assert.Matches("sha=[0-9a-f]{8} -->", edit.Text);
    }

    [Fact]
    public void A_file_without_the_section_gets_it_after_one_blank_line()
    {
        AgentSectionEdit edit = AgentSection.Apply(Notes + "\n\n", Body, force: false);

        Assert.Equal(AgentSectionResult.Appended, edit.Result);
        Assert.Equal($"# Shop\n\nBuild with dotnet build.\n\n{AgentSection.Section(Body)}\n", edit.Text);
    }

    [Fact]
    public void A_second_run_leaves_the_file_as_it_is()
    {
        string once = AgentSection.Apply(Notes, Body, force: false).Text;

        AgentSectionEdit twice = AgentSection.Apply(once, Body, force: false);

        Assert.Equal(AgentSectionResult.Unchanged, twice.Result);
        Assert.Equal(once, twice.Text);
    }

    [Fact]
    public void An_untouched_section_is_brought_up_to_date_and_the_rest_kept()
    {
        string once = AgentSection.Apply(Notes, Body, force: false).Text + "More notes after it.\n";

        AgentSectionEdit edit = AgentSection.Apply(once, NewBody, force: false);

        Assert.Equal(AgentSectionResult.Updated, edit.Result);
        Assert.Equal($"# Shop\n\nBuild with dotnet build.\n\n{AgentSection.Section(NewBody)}\nMore notes after it.\n", edit.Text);
    }

    [Fact]
    public void A_section_edited_by_hand_is_refused_unless_forced()
    {
        string edited = AgentSection.Apply(Notes, Body, force: false).Text.Replace("first", "first, please", StringComparison.Ordinal);

        AgentSectionEdit refused = AgentSection.Apply(edited, NewBody, force: false);
        AgentSectionEdit forced = AgentSection.Apply(edited, NewBody, force: true);

        Assert.Equal(AgentSectionResult.Refused, refused.Result);
        Assert.Equal(edited, refused.Text);
        Assert.Equal(AgentSectionResult.Updated, forced.Result);
        Assert.Equal($"# Shop\n\nBuild with dotnet build.\n\n{AgentSection.Section(NewBody)}\n", forced.Text);
    }

    [Fact]
    public void An_edited_section_is_refused_even_when_its_text_is_what_would_be_written()
    {
        string edited = AgentSection.Apply(Notes, Body, force: false).Text
            .Replace(AgentSection.Sha(Body), "00000000", StringComparison.Ordinal);

        Assert.Equal(AgentSectionResult.Refused, AgentSection.Apply(edited, Body, force: false).Result);
    }

    [Theory]
    [InlineData("# Shop\n<!-- orihosts:begin sha=12345678 -->\nRun it.\n")]
    [InlineData("# Shop\n<!-- orihosts:begin sha=12345678 -->\nRun it.\n<!-- orihosts:begin sha=12345678 -->\n<!-- orihosts:end -->\n")]
    [InlineData("# Shop\n<!-- orihosts:end -->\nRun it.\n<!-- orihosts:begin sha=12345678 -->\n")]
    [InlineData("# Shop\nRun it.\n<!-- orihosts:end -->\n")]
    public void Damaged_markers_are_refused_and_forced_only_between_the_markers(string damaged)
    {
        Assert.Equal(AgentSectionResult.Refused, AgentSection.Apply(damaged, Body, force: false).Result);

        AgentSectionEdit forced = AgentSection.Apply(damaged, Body, force: true);

        Assert.Equal(AgentSectionResult.Updated, forced.Result);
        Assert.StartsWith("# Shop\n", forced.Text, StringComparison.Ordinal);
        Assert.Single(forced.Text.Split('\n'), line => line.StartsWith("<!-- orihosts:begin", StringComparison.Ordinal));
        Assert.Single(forced.Text.Split('\n'), line => line == "<!-- orihosts:end -->");
        Assert.Equal(AgentSectionResult.Unchanged, AgentSection.Apply(forced.Text, Body, force: false).Result);
    }

    [Fact]
    public void Windows_line_endings_are_kept()
    {
        string crlf = Notes.Replace("\n", "\r\n", StringComparison.Ordinal);

        string text = AgentSection.Apply(crlf, Body, force: false).Text;

        Assert.DoesNotContain("\n", text.Replace("\r\n", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.EndsWith("-->\r\n", text, StringComparison.Ordinal);
        Assert.False(text.EndsWith("\r\n\r\n", StringComparison.Ordinal));
        Assert.Equal(AgentSectionResult.Unchanged, AgentSection.Apply(text, Body, force: false).Result);
    }

    [Fact]
    public void A_byte_order_mark_is_kept()
    {
        string text = AgentSection.Apply("\uFEFF" + Notes, Body, force: false).Text;

        Assert.StartsWith("\uFEFF# Shop", text, StringComparison.Ordinal);
        Assert.Equal(1, text.Count(c => c == '\uFEFF'));
    }

    [Fact]
    public void A_UTF_8_file_with_a_byte_order_mark_is_written_back_with_it()
    {
        byte[] bytes = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("# Caf\u00E9\n")];

        AgentFile file = AgentFile.Read(bytes);
        byte[] written = file.Encode(AgentSection.Apply(file.Text, Body, force: false).Text);

        Assert.Null(file.Problem);
        Assert.Equal([0xEF, 0xBB, 0xBF], written[..3]);
        Assert.StartsWith("\uFEFF# Caf\u00E9\n", Encoding.UTF8.GetString(written), StringComparison.Ordinal);
    }

    [Fact]
    public void A_UTF_8_file_without_a_byte_order_mark_gets_none()
    {
        AgentFile file = AgentFile.Read(Encoding.UTF8.GetBytes("# Caf\u00E9\n"));
        byte[] written = file.Encode(AgentSection.Apply(file.Text, Body, force: false).Text);

        Assert.Equal((byte)'#', written[0]);
        Assert.StartsWith("# Caf\u00E9\n", new UTF8Encoding(false, true).GetString(written), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_UTF_16_file_with_a_byte_order_mark_is_written_back_in_UTF_16(bool bigEndian)
    {
        var utf16 = new UnicodeEncoding(bigEndian, byteOrderMark: true);
        byte[] bytes = [.. utf16.GetPreamble(), .. utf16.GetBytes("# Caf\u00E9\r\n")];

        AgentFile file = AgentFile.Read(bytes);
        byte[] written = file.Encode(AgentSection.Apply(file.Text, Body, force: false).Text);

        Assert.Null(file.Problem);
        Assert.Equal(utf16.GetPreamble(), written[..2]);
        string text = utf16.GetString(written);
        Assert.StartsWith("\uFEFF# Caf\u00E9\r\n", text, StringComparison.Ordinal);
        Assert.Contains("<!-- orihosts:end -->\r\n", text, StringComparison.Ordinal);
        Assert.Equal(AgentSectionResult.Unchanged, AgentSection.Apply(AgentFile.Read(written).Text, Body, force: false).Result);
    }

    [Fact]
    public void A_file_in_a_code_page_with_a_letter_UTF_8_does_not_allow_is_refused()
    {
        byte[] bytes = [.. Encoding.ASCII.GetBytes("# Caf"), 0xE9, (byte)'\n'];   // an e with an acute accent, as Windows-1252 saves it

        AgentFile file = AgentFile.Read(bytes);

        Assert.Null(file.Text);
        Assert.Contains("is not UTF-8", file.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_UTF_16_file_without_a_byte_order_mark_is_refused()
    {
        AgentFile file = AgentFile.Read(Encoding.Unicode.GetBytes("# Shop\n"));

        Assert.Contains("NUL", file.Problem, StringComparison.Ordinal);
    }
}
