using ChilliSource.Cloud.Core.Email;
using RestSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ChilliSource.Cloud.Core.Tests;

public class CommonHelperTests
{
    [Theory]
    [InlineData("item", 0, true, "0 items")]
    [InlineData("item", 1, true, "1 item")]
    [InlineData("item", 2, true, "2 items")]
    [InlineData("person", 3, false, "people")]
    [InlineData("person", 1, false, "person")]
    public void ToPlural_PluralisesUnlessOne(string word, int count, bool outputCount, string expected)
    {
        Assert.Equal(expected, word.ToPlural(count, outputCount));
    }

    [Fact]
    public void ToDateTimeOffset_FromUtc_UsesZoneOffset()
    {
        var summer = new DateTime(2024, 1, 15, 2, 0, 0, DateTimeKind.Utc);
        var winter = new DateTime(2024, 7, 15, 2, 0, 0, DateTimeKind.Utc);

        Assert.Equal(new DateTimeOffset(2024, 1, 15, 13, 0, 0, TimeSpan.FromHours(11)), summer.ToDateTimeOffset("Australia/Sydney"));
        Assert.Equal(TimeSpan.FromHours(11), summer.ToDateTimeOffset("Australia/Sydney").Offset);
        Assert.Equal(new DateTimeOffset(2024, 7, 15, 12, 0, 0, TimeSpan.FromHours(10)), winter.ToDateTimeOffset("Australia/Sydney"));
        Assert.Equal(TimeSpan.FromHours(10), winter.ToDateTimeOffset("Australia/Sydney").Offset);
    }

    [Fact]
    public void ToDateTimeOffset_UnspecifiedKind_IsTakenAsUtc()
    {
        var unspecified = new DateTime(2024, 1, 15, 2, 0, 0, DateTimeKind.Unspecified);
        Assert.Equal(new DateTimeOffset(2024, 1, 15, 2, 0, 0, TimeSpan.Zero), unspecified.ToDateTimeOffset("Australia/Sydney"));
    }

    [Fact]
    public void ToDateTimeOffset_AlreadyInTimeZone_KeepsLocalTime()
    {
        var local = new DateTime(2024, 1, 15, 9, 30, 0);
        var result = local.ToDateTimeOffset("Australia/Sydney", alreadyInTimeZone: true);

        Assert.Equal(local, result.DateTime);
        Assert.Equal(TimeSpan.FromHours(11), result.Offset);
    }

    [Fact]
    public void ToDateTimeOffset_SkippedLocalTime_MovesForward()
    {
        //Sydney clocks went from 02:00 to 03:00 on 6 October 2024.
        var result = new DateTime(2024, 10, 6, 2, 30, 0).ToDateTimeOffset("Australia/Sydney", alreadyInTimeZone: true);

        Assert.Equal(new DateTimeOffset(2024, 10, 6, 3, 30, 0, TimeSpan.FromHours(11)), result);
    }

    [Fact]
    public void ToDateTimeOffset_UnknownZone_Throws()
    {
        Assert.ThrowsAny<Exception>(() => DateTime.UtcNow.ToDateTimeOffset("Not/AZone"));
        Assert.Throws<ArgumentNullException>(() => DateTime.UtcNow.ToDateTimeOffset(null));
    }

    [Fact]
    public void DateTimeOffsetUtcNow_Timezone_IsNowWithZoneOffset()
    {
        var before = DateTimeOffset.UtcNow;
        var result = TimeZoneHelper.DateTimeOffsetUtcNow("Asia/Kolkata");
        var after = DateTimeOffset.UtcNow;

        Assert.Equal(new TimeSpan(5, 30, 0), result.Offset);
        Assert.InRange(result, before, after);
    }

    [Fact]
    public void DateTimeOffsetUtcNow_WithoutTime_IsMidnightToday()
    {
        var result = TimeZoneHelper.DateTimeOffsetUtcNow("Asia/Kolkata", includeTimeComponent: false);
        var today = DateTime.UtcNow.ToTimezone("Asia/Kolkata").Date;

        Assert.Equal(TimeSpan.Zero, result.TimeOfDay);
        Assert.Equal(new TimeSpan(5, 30, 0), result.Offset);
        Assert.Equal(today, result.Date);
    }

    [Fact]
    public void DateTimeOffsetUtcNow_Offset_UsesAZoneWithThatOffset()
    {
        var offset = new TimeSpan(5, 30, 0); //India has no daylight saving, so a zone with this offset always exists
        var before = DateTimeOffset.UtcNow;
        var result = TimeZoneHelper.DateTimeOffsetUtcNow(offset);

        Assert.Equal(offset, result.Offset);
        Assert.InRange(result, before, DateTimeOffset.UtcNow);
        Assert.Equal(TimeSpan.Zero, TimeZoneHelper.DateTimeOffsetUtcNow(offset, includeTimeComponent: false).TimeOfDay);
    }

    [Fact]
    public void DateTimeOffsetUtcNow_UnusedOffset_Throws()
    {
        Assert.Throws<ArgumentException>(() => TimeZoneHelper.DateTimeOffsetUtcNow(new TimeSpan(0, 7, 0)));
    }

    [Fact]
    public void ToPagedList_KeepsSourcePagingCounts()
    {
        var source = new PagedList<int> { 1, 2, 3 };
        source.PageCount = 4;
        source.CurrentPage = 2;
        source.PageSize = 3;
        source.TotalCount = 11;
        source.UnfilteredCount = 20;

        var result = source.Select(x => $"row {x}").ToPagedList(source);

        Assert.Equal(new[] { "row 1", "row 2", "row 3" }, result);
        Assert.Equal(4, result.PageCount);
        Assert.Equal(2, result.CurrentPage);
        Assert.Equal(3, result.PageSize);
        Assert.Equal(11, result.TotalCount);
        Assert.Equal(20, result.UnfilteredCount);
    }

    [Fact]
    public void ToPagedList_NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => new[] { 1 }.ToPagedList((PagedList<int>)null));
        Assert.Throws<ArgumentNullException>(() => ((IEnumerable<int>)null).ToPagedList(new PagedList<int>()));
    }

    [Theory]
    [InlineData("jane@example.com", null, "jane@example.com")]
    [InlineData(null, "jane@example.com", "jane@example.com")]
    [InlineData("", "jane@example.com", "jane@example.com")]
    [InlineData("not an email", "jane@example.com", "jane@example.com")]
    [InlineData("jane@example.com; joe@example.com", null, "jane@example.com")]
    [InlineData("jane@example.com, joe@example.com", null, "jane@example.com")]
    [InlineData("jane@example.com (Jane)", null, "jane@example.com")]
    [InlineData("not an email", "also not", null)]
    [InlineData(null, null, null)]
    public void ValidEmail_ReturnsFirstValidAddress(string first, string second, string expected)
    {
        Assert.Equal(expected, EmailExtensions.ValidEmail(first, second));
    }

    [Fact]
    public void ValidEmail_NullArray_ReturnsNull()
    {
        Assert.Null(EmailExtensions.ValidEmail(null));
        Assert.Null(EmailExtensions.ValidEmail());
    }

    [Fact]
    public void RestSharp_TryGetValue_MatchesNameIgnoringCase()
    {
        var request = new RestRequest();
        request.AddHeader("X-Test", "value");

        Assert.True(request.Parameters.TryGetValue("x-test", out var value));
        Assert.Equal("value", value);
        Assert.False(request.Parameters.TryGetValue("missing", out value));
        Assert.Null(value);
        Assert.False(((RequestParameters)null).TryGetValue("x-test", out _));
    }

    [Fact]
    public void RestSharp_TryGetTimestamp_ParsesAsUtc()
    {
        var request = new RestRequest();
        request.AddHeader("stamp", "2024-03-05T01:02:03.4560000Z");
        request.AddHeader("bad", "not a date");

        Assert.True(request.Parameters.TryGetTimestamp("stamp", out var value));
        Assert.Equal(new DateTime(2024, 3, 5, 1, 2, 3, 456, DateTimeKind.Utc), value);
        Assert.Equal(DateTimeKind.Utc, value.Kind);
        Assert.False(request.Parameters.TryGetTimestamp("bad", out _));
        Assert.False(request.Parameters.TryGetTimestamp("missing", out _));
    }

    [Fact]
    public async Task TimingInterceptor_StampsRequestAndResponseTimes()
    {
        var interceptor = new TimingInterceptor();
        var request = new RestRequest();
        var before = DateTime.UtcNow.AddSeconds(-1);

        await interceptor.BeforeRequest(request, CancellationToken.None);
        await interceptor.AfterRequest(new RestResponse(request), CancellationToken.None);

        Assert.True(request.Parameters.TryGetTimestamp(TimingInterceptor.RequestTimestampKey, out var sent));
        Assert.True(request.Parameters.TryGetTimestamp(TimingInterceptor.ResponseTimestampKey, out var received));
        Assert.InRange(sent, before, received);
        Assert.InRange(received, sent, DateTime.UtcNow.AddSeconds(1));
    }
}
