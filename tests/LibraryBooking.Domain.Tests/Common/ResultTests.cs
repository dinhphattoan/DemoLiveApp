using LibraryBooking.Domain.Common;

namespace LibraryBooking.Domain.Tests.Common;

public sealed class ResultTests
{
    [Fact]
    public void Success_exposes_value_without_errors()
    {
        var result = Result<int>.Success(42);

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(42, result.Value);
        Assert.Empty(result.Errors);
        Assert.True(result.TryGetValue(out var value));
        Assert.Equal(42, value);
    }

    [Fact]
    public void Failure_exposes_validation_errors_without_a_value()
    {
        var error = new ValidationError("required", "name", "Name is required.");
        var result = Result<string>.Failure([error]);

        Assert.True(result.IsFailure);
        Assert.False(result.IsSuccess);
        Assert.Equal(new[] { error }, result.Errors);
        Assert.False(result.TryGetValue(out _));
        Assert.Throws<InvalidOperationException>(() => _ = result.Value);
    }

    [Fact]
    public void Failure_requires_at_least_one_error()
    {
        Assert.Throws<ArgumentException>(() => Result<int>.Failure([]));
    }
}
