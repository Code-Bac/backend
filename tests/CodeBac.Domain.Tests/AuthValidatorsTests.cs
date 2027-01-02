using CodeBac.Application.DTOs.Auth;
using CodeBac.Application.Validators.Auth;
using FluentAssertions;

namespace CodeBac.Domain.Tests;

public class AuthValidatorsTests
{
    [Fact]
    public void LoginValidator_AcceptsValidCredentials()
    {
        var result = new LoginValidator().Validate(new LoginDto("student@codebac.org", "StrongPass!1"));
        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("", "StrongPass!1", "Email")]
    [InlineData("not-an-email", "StrongPass!1", "Email")]
    [InlineData("student@codebac.org", "", "Password")]
    public void LoginValidator_RejectsSingleInvalidField(string email, string password, string expectedProperty)
    {
        var result = new LoginValidator().Validate(new LoginDto(email, password));
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == expectedProperty);
    }

    [Fact]
    public void StudentRegisterValidator_AcceptsValidRequest()
    {
        var result = new StudentRegisterValidator().Validate(ValidStudent());
        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("Short1!", "Password")]
    [InlineData("lowercase1!", "Password")]
    [InlineData("UPPERCASE1!", "Password")]
    [InlineData("NoDigitsHere!", "Password")]
    [InlineData("NoSpecial123", "Password")]
    public void StudentRegisterValidator_RejectsWeakPassword(string weakPassword, string expectedProperty)
    {
        var dto = ValidStudent() with { Password = weakPassword, ConfirmPassword = weakPassword };
        var result = new StudentRegisterValidator().Validate(dto);
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == expectedProperty);
    }

    [Fact]
    public void StudentRegisterValidator_RejectsInvalidNameEmailAndConfirmation()
    {
        var validator = new StudentRegisterValidator();

        validator.Validate(ValidStudent() with { FullName = "" })
            .Errors.Should().Contain(e => e.PropertyName == nameof(StudentRegisterDto.FullName));
        validator.Validate(ValidStudent() with { FullName = new string('A', 101) })
            .Errors.Should().Contain(e => e.PropertyName == nameof(StudentRegisterDto.FullName));
        validator.Validate(ValidStudent() with { Email = "invalid-email" })
            .Errors.Should().Contain(e => e.PropertyName == nameof(StudentRegisterDto.Email));
        validator.Validate(ValidStudent() with { ConfirmPassword = "DifferentPassword!1" })
            .Errors.Should().Contain(e => e.PropertyName == nameof(StudentRegisterDto.ConfirmPassword));
    }

    [Fact]
    public void ParentRegisterValidator_AcceptsValidRequest()
    {
        var result = new ParentRegisterValidator().Validate(ValidParent());
        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("SHORT")]
    [InlineData("1234567890123")]
    public void ParentRegisterValidator_RejectsInvalidLinkingCodeLength(string linkingCode)
    {
        var dto = ValidParent() with { LinkingCode = linkingCode };
        var result = new ParentRegisterValidator().Validate(dto);
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == nameof(ParentRegisterDto.LinkingCode));
    }

    private static StudentRegisterDto ValidStudent() => new()
    {
        FullName = "Sara Ali",
        Email = "sara@codebac.org",
        Password = "StrongPass!1",
        ConfirmPassword = "StrongPass!1"
    };

    private static ParentRegisterDto ValidParent() => new()
    {
        FullName = "Omar Ali",
        Email = "omar@codebac.org",
        Password = "StrongPass!1",
        ConfirmPassword = "StrongPass!1",
        LinkingCode = "ABCD1234"
    };
}
