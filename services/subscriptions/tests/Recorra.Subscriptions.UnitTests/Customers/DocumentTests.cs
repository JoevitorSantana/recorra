using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.UnitTests.Customers;

public class DocumentTests
{
    [Theory(DisplayName = nameof(Parse_ValidCpf_ShouldNormalize))]
    [Trait("Domain", "Document")]
    [InlineData("529.982.247-25", "52998224725")]
    [InlineData("52998224725", "52998224725")]
    [InlineData(" 111.444.777-35 ", "11144477735")]
    public void Parse_ValidCpf_ShouldNormalize(string input, string expected)
    {
        var document = Document.Parse(input);

        document.Value.ShouldBe(expected);
        document.Type.ShouldBe(DocumentType.Cpf);
    }

    [Theory(DisplayName = nameof(Parse_ValidCnpj_ShouldNormalize))]
    [Trait("Domain", "Document")]
    [InlineData("11.222.333/0001-81", "11222333000181")]
    [InlineData("11444777000161", "11444777000161")]
    // CNPJ alfanumérico (exemplo oficial da Receita Federal)
    [InlineData("12.ABC.345/01DE-35", "12ABC34501DE35")]
    // letras minúsculas são normalizadas
    [InlineData("12.abc.345/01de-35", "12ABC34501DE35")]
    [InlineData("A1B2C3D4E5F668", "A1B2C3D4E5F668")]
    public void Parse_ValidCnpj_ShouldNormalize(string input, string expected)
    {
        var document = Document.Parse(input);

        document.Value.ShouldBe(expected);
        document.Type.ShouldBe(DocumentType.Cnpj);
    }

    [Theory(DisplayName = nameof(Parse_InvalidDocument_ShouldThrow))]
    [Trait("Domain", "Document")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("123")]
    [InlineData("529.982.247-24")]        // CPF com DV errado
    [InlineData("111.111.111-11")]        // CPF com todos os dígitos iguais
    [InlineData("11.222.333/0001-82")]    // CNPJ com DV errado
    [InlineData("00.000.000/0000-00")]    // CNPJ com todos iguais
    [InlineData("12.ABC.345/01DE-36")]    // CNPJ alfanumérico com DV errado
    [InlineData("12.ABC.345/01DE-AB")]    // DV nunca tem letras
    [InlineData("5299822472A")]           // CPF nunca tem letras
    public void Parse_InvalidDocument_ShouldThrow(string? input)
    {
        Should.Throw<DomainException>(() => Document.Parse(input));
    }

    [Theory(DisplayName = nameof(Formatted_ShouldApplyMask))]
    [Trait("Domain", "Document")]
    [InlineData("52998224725", "529.982.247-25")]
    [InlineData("11222333000181", "11.222.333/0001-81")]
    [InlineData("12ABC34501DE35", "12.ABC.345/01DE-35")]
    public void Formatted_ShouldApplyMask(string input, string expected)
    {
        Document.Parse(input).Formatted.ShouldBe(expected);
    }

    [Fact(DisplayName = nameof(Equality_SameDocumentWithDifferentMasks_ShouldBeEqual))]
    [Trait("Domain", "Document")]
    public void Equality_SameDocumentWithDifferentMasks_ShouldBeEqual()
    {
        Document.Parse("529.982.247-25").ShouldBe(Document.Parse("52998224725"));
    }

    [Theory(DisplayName = nameof(TryParse_ShouldReportValidity))]
    [Trait("Domain", "Document")]
    [InlineData("529.982.247-25", true)]
    [InlineData("12.ABC.345/01DE-35", true)]
    [InlineData("529.982.247-24", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TryParse_ShouldReportValidity(string? input, bool expected)
    {
        var valid = Document.TryParse(input, out var document);

        valid.ShouldBe(expected);
        (document is not null).ShouldBe(expected);
    }
}