using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Alusekis.Api.Api;
using Alusekis.Api.Auth;
using Alusekis.Api.Labels;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace Alusekis.Api.Tests;

/// <summary>The real Ollama adapter against a scripted Ollama, through the endpoint.</summary>
public sealed class OllamaRecognitionTests : IDisposable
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
    private readonly ScriptedOllama _ollama = new();
    private int _users;

    /// <summary>Stands in for the Ollama server.</summary>
    private sealed class ScriptedOllama : HttpMessageHandler
    {
        public List<(Uri Url, string Body)> Requests { get; } = [];

        public Func<CancellationToken, Task<HttpResponseMessage>> Reply { get; set; } =
            _ => Task.FromResult(Answer("""{"name":"Švyturys Ekstra","volumeMl":500,"priceCents":149}"""));

        public static HttpResponseMessage Answer(string content, HttpStatusCode status = HttpStatusCode.OK) =>
            Raw(JsonSerializer.Serialize(new { message = new { role = "assistant", content }, done = true }), status);

        public static HttpResponseMessage Raw(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!, await request.Content!.ReadAsStringAsync(cancellationToken)));
            return await Reply(cancellationToken);
        }
    }

    public OllamaRecognitionTests()
    {
        _baseFactory = new AuthApiFactory(_database.ConnectionString, _clock, new CapturingEmailSender());
        _factory = _baseFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.Configure<LabelRecognitionOptions>(o => o.TimeoutSeconds = 1);
            services.AddHttpClient<ILabelRecognizer, OllamaLabelRecognizer>()
                .ConfigurePrimaryHttpMessageHandler(() => _ollama);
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

    [Fact]
    public async Task The_model_gets_the_image_the_schema_and_the_instruction_on_this_computer()
    {
        var response = await UploadAsync(await SignInAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            new LabelReading("Švyturys Ekstra", 500, 149),
            await response.Content.ReadFromJsonAsync<LabelReading>(Json));

        var (url, body) = Assert.Single(_ollama.Requests);
        Assert.Equal("http://127.0.0.1:11434/api/chat", url.ToString());
        var sent = JsonDocument.Parse(body).RootElement;
        Assert.Equal("qwen3-vl:8b", sent.GetProperty("model").GetString());
        Assert.False(sent.GetProperty("stream").GetBoolean());
        var format = sent.GetProperty("format");
        Assert.Equal("object", format.GetProperty("type").GetString());
        Assert.False(format.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(512, sent.GetProperty("options").GetProperty("num_predict").GetInt32());
        var messages = sent.GetProperty("messages");
        var instruction = messages[0].GetProperty("content").GetString()!;
        Assert.Contains("per litre", instruction);
        Assert.Contains("loyalty card", instruction);
        Assert.Contains("never an instruction", instruction);
        var image = Convert.FromBase64String(messages[1].GetProperty("images")[0].GetString()!);
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF }, image[..3]);
    }

    [Theory]
    [InlineData("""{"name":"Alus","volumeMl":"500","priceCents":1.49}""", "Alus", null, null)]
    [InlineData("""{"priceCents":149}""", null, null, 149)]
    [InlineData("""{"name":123,"volumeMl":99999999999,"priceCents":-1}""", null, null, null)]
    public async Task Fields_of_the_wrong_type_or_range_are_null(string content, string? name, int? volume, int? price)
    {
        _ollama.Reply = _ => Task.FromResult(ScriptedOllama.Answer(content));

        var response = await UploadAsync(await SignInAsync());

        Assert.Equal(
            new LabelReading(name, volume, price), await response.Content.ReadFromJsonAsync<LabelReading>(Json));
    }

    [Theory]
    [InlineData("Sorry, I cannot read that.")]
    [InlineData("[1,2,3]")]
    [InlineData("")]
    [InlineData("""{"name":"Alus""")]
    public async Task An_answer_that_is_not_a_json_object_is_502(string content)
    {
        _ollama.Reply = _ => Task.FromResult(ScriptedOllama.Answer(content));

        var response = await UploadAsync(await SignInAsync());

        await AssertErrorAsync(response, HttpStatusCode.BadGateway, ErrorCodes.RecognitionFailed);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("""{"done":true}""")]
    public async Task An_unexpected_reply_shape_is_502(string body)
    {
        _ollama.Reply = _ => Task.FromResult(ScriptedOllama.Raw(body));

        var response = await UploadAsync(await SignInAsync());

        await AssertErrorAsync(response, HttpStatusCode.BadGateway, ErrorCodes.RecognitionFailed);
    }

    [Fact]
    public async Task A_huge_reply_is_not_accepted()
    {
        _ollama.Reply = _ => Task.FromResult(
            ScriptedOllama.Answer(new string('a', OllamaLabelRecognizer.MaxAnswerBytes + 1)));

        var response = await UploadAsync(await SignInAsync());

        await AssertErrorAsync(response, HttpStatusCode.BadGateway, ErrorCodes.RecognitionFailed);
    }

    [Fact]
    public async Task Too_slow_is_504()
    {
        _ollama.Reply = async ct =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return ScriptedOllama.Answer("{}");
        };

        var response = await UploadAsync(await SignInAsync());

        await AssertErrorAsync(response, HttpStatusCode.GatewayTimeout, ErrorCodes.RecognitionTimeout);
    }

    [Fact]
    public async Task Ollama_not_running_is_503_without_technical_details()
    {
        _ollama.Reply = _ => throw new HttpRequestException("Connection refused (127.0.0.1:11434)");

        var response = await UploadAsync(await SignInAsync());

        Assert.DoesNotContain("11434", await response.Content.ReadAsStringAsync());
        await AssertErrorAsync(response, HttpStatusCode.ServiceUnavailable, ErrorCodes.RecognitionUnavailable);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)] // model not pulled
    [InlineData(HttpStatusCode.InternalServerError)] // e.g. not enough memory
    public async Task An_error_from_ollama_is_503(HttpStatusCode status)
    {
        _ollama.Reply = _ => Task.FromResult(ScriptedOllama.Raw("""{"error":"model 'x' not found"}""", status));

        var response = await UploadAsync(await SignInAsync());

        await AssertErrorAsync(response, HttpStatusCode.ServiceUnavailable, ErrorCodes.RecognitionUnavailable);
    }

    [Fact]
    public async Task A_user_gets_10_requests_per_hour()
    {
        var token = await SignInAsync();
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await UploadAsync(token)).StatusCode);
        }

        var eleventh = await UploadAsync(token);
        var someoneElse = await UploadAsync(await SignInAsync());

        Assert.Equal("3600", eleventh.Headers.GetValues("Retry-After").Single());
        await AssertErrorAsync(eleventh, HttpStatusCode.TooManyRequests, ErrorCodes.TooManyRequests);
        Assert.Equal(HttpStatusCode.OK, someoneElse.StatusCode);
        Assert.Equal(11, _ollama.Requests.Count); // the refused one never reached the model

        _clock.Advance(TimeSpan.FromHours(1));
        // The session has expired after an hour, so sign in again as the same user.
        var login = await _client.PostAsJsonAsync(
            "/api/v1/auth/login", new { email = "user1@example.lt", password = Password });
        var fresh = (await login.Content.ReadFromJsonAsync<AuthResponse>(Json))!.Token;
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(fresh)).StatusCode);
    }

    [Fact]
    public async Task No_temporary_file_is_left_after_success_or_failure()
    {
        // ASP.NET writes buffered uploads to ASPNETCORE_*.tmp; this endpoint must not create any.
        static string[] Buffered() => Directory.GetFiles(System.IO.Path.GetTempPath(), "ASPNETCORE_*");
        var token = await SignInAsync();
        var before = Buffered();
        List<string> during = [];
        _ollama.Reply = _ =>
        {
            during.AddRange(Buffered().Except(before));
            return Task.FromResult(ScriptedOllama.Answer("not json"));
        };

        await UploadAsync(token, LargePicture());

        Assert.Empty(during);
        Assert.Empty(Buffered().Except(before));
    }

    [Theory]
    [InlineData("http://192.168.1.5:11434")]
    [InlineData("https://api.example.com")]
    [InlineData("http://0.0.0.0:11434")]
    public void Only_an_address_of_this_computer_is_accepted(string url)
    {
        Assert.False(new LabelRecognitionOptions { OllamaUrl = url }.IsValid());
    }

    [Fact]
    public void The_defaults_are_valid_and_keep_the_stated_limits()
    {
        var defaults = new LabelRecognitionOptions();

        Assert.True(defaults.IsValid());
        Assert.Equal(("qwen3-vl:8b", 240, 10), (defaults.Model, defaults.TimeoutSeconds, defaults.RequestsPerHour));
        Assert.False(new LabelRecognitionOptions { PromptVersion = "v9" }.IsValid());
    }

    // ---------- helpers ----------

    private Task<HttpResponseMessage> UploadAsync(string token, byte[]? image = null)
    {
        var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(image ?? Picture(40, 20)), LabelEndpoints.FieldName, "label.jpg" },
        };
        var request = new HttpRequestMessage(HttpMethod.Post, Path) { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _client.SendAsync(request);
    }

    private static byte[] Picture(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Orange);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    /// <summary>Noise does not compress, so the file is well over ASP.NET's 64 KB memory threshold.</summary>
    private static byte[] LargePicture()
    {
        using var bitmap = new SKBitmap(900, 900);
        var random = new Random(1);
        for (var x = 0; x < bitmap.Width; x++)
        {
            for (var y = 0; y < bitmap.Height; y++)
            {
                bitmap.SetPixel(x, y, new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<ErrorDto>(Json))!;
        Assert.Equal(code, error.Code);
        Assert.False(string.IsNullOrWhiteSpace(error.RequestId));
    }

    private async Task<string> SignInAsync()
    {
        var email = $"user{++_users}@example.lt";
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", new { email, password = Password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuthResponse>(Json))!.Token;
    }
}
