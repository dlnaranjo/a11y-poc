using A11y.Core.Analysis;

namespace A11y.Tests;

public class RedactorTests
{
    [Fact]
    public void Html_keeps_the_tags_and_removes_the_text_and_the_private_attribute_values()
    {
        var result = Redactor.Html("<a href=\"/invoices/42?customer=Maria\" class=\"btn\" title=\"Pay Maria\">Pay Maria Lopez 4,200</a>");

        Assert.Equal("<a href=\"…\" class=\"…\" title=\"…\">…</a>", result);
    }

    [Fact]
    public void Html_keeps_the_small_values_that_explain_the_problem()
    {
        var result = Redactor.Html("<div role=\"button\" tabindex=\"0\" aria-expanded=\"false\" data-user=\"maria\" aria-label=\"Delete Maria\">");

        Assert.Equal("<div role=\"button\" tabindex=\"0\" aria-expanded=\"false\" data-user=\"…\" aria-label=\"…\">", result);
    }

    [Fact]
    public void Html_keeps_the_names_of_attributes_with_no_value()
    {
        Assert.Equal("<input disabled required type=\"text\">", Redactor.Html("<input disabled required type=\"text\">"));
    }

    [Fact]
    public void Html_handles_values_without_quotes_and_self_closing_tags()
    {
        Assert.Equal("<a href=\"…\">…</a>", Redactor.Html("<a href=/x/maria>maria</a>"));
        Assert.Equal("<img src=\"…\" alt=\"…\"/>", Redactor.Html("<img src=\"a.png\" alt=\"Maria\"/>"));
    }

    [Fact]
    public void Html_does_not_let_a_value_with_a_greater_than_sign_leak()
    {
        var result = Redactor.Html("<a title=\"Maria > Lopez\" href=\"/x\">Salary</a>");

        Assert.DoesNotContain("Maria", result);
        Assert.DoesNotContain("Lopez", result);
        Assert.DoesNotContain("Salary", result);
        Assert.Equal("<a title=\"…\" href=\"…\">…</a>", result);
    }

    [Fact]
    public void Html_turns_a_tag_cut_in_half_into_a_mark()
    {
        var result = Redactor.Html("<p>hello</p><a href=\"/secret/maria?x=1");

        Assert.Equal("<p>…</p>…", result);
    }

    [Fact]
    public void Html_removes_comments_scripts_and_styles_content()
    {
        var result = Redactor.Html("<!-- secret maria --><script>var token = \"maria\";</script><style>.maria{}</style><p></p>");

        Assert.Equal("<script>…</script><style>…</style><p></p>", result);
    }

    [Fact]
    public void Html_ignores_a_stray_quote_without_leaking_what_follows()
    {
        var result = Redactor.Html("<a title=\"x\" \"maria lopez>text</a>");

        Assert.DoesNotContain("maria", result);
        Assert.DoesNotContain("lopez", result);
    }

    [Fact]
    public void Html_of_nothing_is_nothing()
    {
        Assert.Equal("", Redactor.Html(null));
        Assert.Equal("", Redactor.Html(""));
    }

    [Fact]
    public void Summary_removes_what_a_message_quotes_and_keeps_the_rest()
    {
        var result = Redactor.Summary("Fix any of the following:\n  Link text \"Maria Lopez\" and 'Salary 4200' is not enough");

        Assert.Equal("Fix any of the following:\n  Link text \"…\" and '…' is not enough", result);
    }

    [Fact]
    public void Summary_leaves_apostrophes_inside_words_alone()
    {
        const string text = "Element's default semantics were not overridden; it's fine, don't change";

        Assert.Equal(text, Redactor.Summary(text));
    }

    [Fact]
    public void Summary_of_nothing_is_nothing()
    {
        Assert.Equal("", Redactor.Summary(null));
    }
}
