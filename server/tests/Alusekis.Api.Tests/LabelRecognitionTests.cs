using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Alusekis.Api.Api;
using Alusekis.Api.Auth;
using Alusekis.Api.Domain;
using Alusekis.Api.Labels;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SkiaSharp;

namespace Alusekis.Api.Tests;

public sealed class LabelRecognitionTests : IDisposable
{
    private const string Password = "correct horse battery";
    private const string Path = "/api/v1/labels/recognize";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly TestDatabase _database = new();
    private readonly FakeClock _clock = new();
    private readonly AuthApiFactory _baseFactory;
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;
    private readonly RecordingRecognizer _recognizer = new();
    private int _users;

    /// <summary>The fake: answers what the test says and keeps what it was given.</summary>
    private sealed class RecordingRecognizer : ILabelRecognizer
    {
        public List<byte[]> Images { get; } = [];

        public Func<LabelReading> Answer { get; set; } = () => new LabelReading("Švyturys Ekstra", 500, 149);

        public Task<LabelReading> RecognizeAsync(ReadOnlyMemory<byte> jpeg, CancellationToken cancellationToken)
        {
            Images.Add(jpeg.ToArray());
            return Task.FromResult(Answer());
        }
    }

    public LabelRecognitionTests()
    {
        _baseFactory = new AuthApiFactory(_database.ConnectionString, _clock, new CapturingEmailSender());
        _factory = _baseFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ILabelRecognizer>();
            services.AddSingleton<ILabelRecognizer>(_recognizer);
        }));
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        _baseFactory.Dispose();
        _database.Dispose();
    }

    // ---------- success ----------

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    public async Task A_jpeg_or_png_gives_the_suggested_values_and_writes_nothing(SKEncodedImageFormat format)
    {
        var token = await SignInAsync(Role.User);
        var before = await CountRowsAsync();

        var response = await UploadAsync(token, Picture(40, 20, format));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reading = (await response.Content.ReadFromJsonAsync<LabelReading>(Json))!;
        Assert.Equal(new LabelReading("Švyturys Ekstra", 500, 149), reading);
        Assert.Equal(before, await CountRowsAsync());
    }

    [Fact]
    public async Task Unrecognized_fields_are_sent_as_null()
    {
        var token = await SignInAsync(Role.User);
        _recognizer.Answer = () => new LabelReading(null, null, 149);

        var response = await UploadAsync(token, Picture(40, 20));

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, body.GetProperty("name").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("volumeMl").ValueKind);
        Assert.Equal(149, body.GetProperty("priceCents").GetInt32());
    }

    [Fact]
    public async Task What_the_model_says_is_checked_before_it_reaches_the_app()
    {
        var token = await SignInAsync(Role.User);
        _recognizer.Answer = () => new LabelReading(new string('a', 151), 0, 50_001);

        var response = await UploadAsync(token, Picture(40, 20));

        Assert.Equal(new LabelReading(null, null, null), await response.Content.ReadFromJsonAsync<LabelReading>(Json));
    }

    [Theory]
    [InlineData("  Utenos\r\n\tPorteris  ", "Utenos Porteris")]
    [InlineData("Alus\u0007‮", "Alus")]
    [InlineData("a", null)]
    [InlineData("---", null)]
    [InlineData("", null)]
    public void Names_are_reduced_to_one_line_of_plain_text(string raw, string? expected)
    {
        Assert.Equal(expected, LabelSanitizer.Clean(new LabelReading(raw, null, null)).Name);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(50_000, 50_000)]
    [InlineData(0, null)]
    [InlineData(-5, null)]
    [InlineData(50_001, null)]
    public void Prices_and_volumes_outside_the_limits_become_null(int raw, int? expected)
    {
        var cleaned = LabelSanitizer.Clean(new LabelReading(null, raw, raw));

        Assert.Equal((expected, expected), (cleaned.VolumeMl, cleaned.PriceCents));
    }

    // ---------- the image ----------

    [Fact]
    public async Task Exif_is_removed_the_picture_is_turned_upright_and_scaled_down()
    {
        var token = await SignInAsync(Role.User);
        var original = WithExif(Picture(4000, 2000), orientation: 6, note: "SECRET-GPS-54.68");

        var response = await UploadAsync(token, original);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var sent = Assert.Single(_recognizer.Images);
        var text = Encoding.Latin1.GetString(sent);
        Assert.DoesNotContain("Exif", text);
        Assert.DoesNotContain("SECRET-GPS", text);
        using var image = SKBitmap.Decode(sent);
        Assert.Equal((640, 1280), (image.Width, image.Height)); // rotated by 90 degrees, longest side 1280
    }

    [Fact]
    public async Task A_small_picture_is_not_enlarged()
    {
        var token = await SignInAsync(Role.User);

        await UploadAsync(token, Picture(300, 200, SKEncodedImageFormat.Png));

        using var image = SKBitmap.Decode(Assert.Single(_recognizer.Images));
        Assert.Equal((300, 200), (image.Width, image.Height));
    }

    /// <summary>A red mark in the stored top-left corner must end up where the EXIF value says.</summary>
    [Theory]
    [InlineData(1, false, false, false)]
    [InlineData(2, false, true, false)]
    [InlineData(3, false, true, true)]
    [InlineData(4, false, false, true)]
    [InlineData(5, true, false, false)]
    [InlineData(6, true, true, false)]
    [InlineData(7, true, true, true)]
    [InlineData(8, true, false, true)]
    public void Every_exif_orientation_is_applied_to_the_pixels(byte orientation, bool sideways, bool right, bool bottom)
    {
        using var stored = new SKBitmap(80, 40);
        stored.Erase(SKColors.Blue);
        stored.Erase(SKColors.Red, new SKRectI(0, 0, 16, 16));
        using var image = SKImage.FromBitmap(stored);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 100);

        var prepared = ImagePreparer.Prepare(WithExif(data.ToArray(), orientation, "x"));

        using var result = SKBitmap.Decode(prepared.Jpeg);
        Assert.Equal(sideways ? (40, 80) : (80, 40), (result.Width, result.Height));
        var mark = result.GetPixel(right ? result.Width - 8 : 8, bottom ? result.Height - 8 : 8);
        Assert.True(mark.Red > 200 && mark.Blue < 60, $"orientation {orientation}: {mark}");
    }

    // ---------- bad uploads ----------

    [Theory]
    [InlineData("GIF89a-not-allowed")]
    [InlineData("%PDF-1.7")]
    [InlineData("just text in a file called photo.jpg")]
    public async Task Other_content_is_415_whatever_the_name_says(string content)
    {
        var token = await SignInAsync(Role.User);

        var response = await UploadAsync(token, Encoding.ASCII.GetBytes(content), fileName: "photo.jpg");

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal(ErrorCodes.UnsupportedMediaType, await CodeAsync(response));
        Assert.Empty(_recognizer.Images);
    }

    [Fact]
    public async Task A_damaged_image_is_422()
    {
        var token = await SignInAsync(Role.User);

        var response = await UploadAsync(token, [0xFF, 0xD8, 0xFF, 0x00, 0x01, 0x02]);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ErrorCodes.ImageInvalid, await CodeAsync(response));
        Assert.Empty(_recognizer.Images);
    }

    [Theory]
    [InlineData(LabelEndpoints.MaxImageBytes + 1)]
    [InlineData(7 * 1024 * 1024)]
    public async Task More_than_5_MB_is_413(int size)
    {
        var token = await SignInAsync(Role.User);
        var content = new byte[size];
        content[0] = 0xFF;
        content[1] = 0xD8;
        content[2] = 0xFF;

        var response = await UploadAsync(token, content);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(ErrorCodes.PayloadTooLarge, await CodeAsync(response));
        Assert.Empty(_recognizer.Images);
    }

    [Fact]
    public async Task A_missing_image_part_and_a_json_body_are_refused()
    {
        var token = await SignInAsync(Role.User);

        var missing = await UploadAsync(token, Picture(10, 10), field: "photo");
        var json = new HttpRequestMessage(HttpMethod.Post, Path) { Content = JsonContent.Create(new { image = "x" }) };
        json.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await _client.SendAsync(json)).StatusCode);
        Assert.Empty(_recognizer.Images);
    }

    // ---------- who may ----------

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData(Role.Guest, HttpStatusCode.Forbidden)]
    public async Task Only_a_signed_in_user_may_recognize(Role? role, HttpStatusCode expected)
    {
        var token = role is { } r ? await SignInAsync(r) : null;

        var response = await UploadAsync(token, Picture(10, 10));

        Assert.Equal(expected, response.StatusCode);
        Assert.Empty(_recognizer.Images);
    }

    // ---------- helpers ----------

    private Task<HttpResponseMessage> UploadAsync(
        string? token, byte[] content, string field = LabelEndpoints.FieldName, string fileName = "label.jpg")
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(content), field, fileName } };
        var request = new HttpRequestMessage(HttpMethod.Post, Path) { Content = form };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return _client.SendAsync(request);
    }

    private static byte[] Picture(int width, int height, SKEncodedImageFormat format = SKEncodedImageFormat.Jpeg)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Orange);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    /// <summary>Puts an EXIF block with an orientation, and a comment, right after the JPEG start marker.</summary>
    private static byte[] WithExif(byte[] jpeg, byte orientation, string note)
    {
        byte[] exif =
        [
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, // TIFF header, little endian
            1, 0, // one entry
            0x12, 0x01, 3, 0, 1, 0, 0, 0, orientation, 0, 0, 0, // Orientation
            0, 0, 0, 0, // no further directory
        ];

        static byte[] Segment(byte marker, byte[] payload) =>
            [0xFF, marker, (byte)((payload.Length + 2) >> 8), (byte)((payload.Length + 2) & 0xFF), .. payload];

        return [.. jpeg[..2], .. Segment(0xE1, exif), .. Segment(0xFE, Encoding.ASCII.GetBytes(note)), .. jpeg[2..]];
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ErrorDto>(Json))!.Code;

    private async Task<(int, int, int, int)> CountRowsAsync()
    {
        await using var db = _database.CreateContext();
        return (
            await db.Products.CountAsync(),
            await db.PriceEntries.CountAsync(),
            await db.AuditEntries.CountAsync(),
            await db.RequestResults.CountAsync());
    }

    private async Task<string> SignInAsync(Role role)
    {
        var email = $"user{++_users}@example.lt";
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", new { email, password = Password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>(Json))!;

        await using var db = _database.CreateContext();
        (await db.Users.SingleAsync(u => u.Id == auth.User.Id)).Role = role;
        await db.SaveChangesAsync();
        return auth.Token;
    }
}
