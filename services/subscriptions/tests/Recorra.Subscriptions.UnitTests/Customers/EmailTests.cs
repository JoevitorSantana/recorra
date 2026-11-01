using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.UnitTests.Customers;

public class EmailTests
{
    [Theory(DisplayName = nameof(Parse_Valid_ShouldNormalizeToLowerCase))]
    [Trait("Domain", "Email")]
    [InlineData("joe@exemplo.com", "joe@exemplo.com")]
    [InlineData("  Joe.Silva@Exemplo.com.br ", "joe.silva@exemplo.com.br")]
    public void Parse_Valid_ShouldNormalizeToLowerCase(string input, string expected)
    {
        Email.Parse(input).Value.ShouldBe(expected);
    }

    [Theory(DisplayName = nameof(Parse_Invalid_ShouldThrow))]
    [Trait("Domain", "Email")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("joe")]
    [InlineData("joe@")]
    [InlineData("@exemplo.com")]
    [InlineData("joe@localhost")]
    [InlineData("joe silva@exemplo.com")]
    [InlineData("Joe <joe@exemplo.com>")]
    public void Parse_Invalid_ShouldThrow(string? input)
    {
        Should.Throw<DomainException>(() => Email.Parse(input));
    }

    [Fact(DisplayName = nameof(Parse_TooLong_ShouldThrow))]
    [Trait("Domain", "Email")]
    public void Parse_TooLong_ShouldThrow()
    {
        var email = new string('a', 250) + "@x.com";

        Should.Throw<DomainException>(() => Email.Parse(email));
    }

    [Theory(DisplayName = nameof(TryParse_ShouldReportValidity))]
    [Trait("Domain", "Email")]
    [InlineData("joe@exemplo.com", true)]
    [InlineData("joe@localhost", false)]
    [InlineData(null, false)]
    public void TryParse_ShouldReportValidity(string? input, bool expected)
    {
        var valid = Email.TryParse(input, out var email);

        valid.ShouldBe(expected);
        (email is not null).ShouldBe(expected);
    }
}