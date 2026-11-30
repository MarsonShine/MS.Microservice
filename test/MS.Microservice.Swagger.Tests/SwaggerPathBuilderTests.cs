using FluentAssertions;
using MS.Microservice.Swagger;
using Xunit;

namespace MS.Microservice.Swagger.Tests;

public sealed class SwaggerPathBuilderTests
{
    [Theory]
    [InlineData(null, "swagger", "swagger/{documentName}/swagger.json")]
    [InlineData("docs", "docs", "docs/{documentName}/swagger.json")]
    [InlineData("/docs/api/", "docs/api", "docs/api/{documentName}/swagger.json")]
    [InlineData("", "", "{documentName}/swagger.json")]
    [InlineData("///", "swagger", "swagger/{documentName}/swagger.json")]
    [InlineData("/  /", "swagger", "swagger/{documentName}/swagger.json")]
    public void OnePrefixDeterminesTheUiAndJsonRouteTemplate(
        string? configuredPrefix, string expectedUi, string expectedRoute)
    {
        var prefix = SwaggerPathBuilder.NormalizeRoutePrefix(configuredPrefix);

        prefix.Should().Be(expectedUi);
        SwaggerPathBuilder.BuildRouteTemplate(prefix).Should().Be(expectedRoute);
    }

    [Fact]
    public void DocumentNameIsEncodedAsOneRelativeUrlSegment()
        => Assert.Equal("./v2%20%23beta/swagger.json", SwaggerPathBuilder.BuildJsonEndpoint("v2 #beta"));
}
