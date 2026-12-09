using System.Net;
using System.Security;
using System.Text;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SeinServices.Api.Models.DeskBuddy.Requests;

namespace SeinServices.Api.Controllers.DeskBuddy;

public sealed partial class DeskBuddyController
{
    [HttpPost("speech")]
    [EnableRateLimiting("deskbuddy-speech")]
    [RequestSizeLimit(16 * 1024)]
    public async Task<IActionResult> Speech([FromBody] ChatRequestDto request,
        [FromHeader(Name = "X-Device-Key")] string? deviceKey, [FromServices] IHttpClientFactory clients,
        CancellationToken cancellationToken)
    {
        if (CheckDeviceKey(deviceKey) is { } failure)
            return failure;

        var settings = options.Value;
        var region = settings.AzureSpeechRegion;
        if (string.IsNullOrWhiteSpace(settings.AzureSpeechKey) || string.IsNullOrEmpty(region)
            || !region.All(c => char.IsAsciiLetterOrDigit(c)))
            return StatusCode(503, CreateErrorResponse("DESKBUDDY_SPEECH_NOT_CONFIGURED", "서버에 Azure Speech 키와 리전을 설정해주세요."));

        if (string.IsNullOrWhiteSpace(request.Message) || request.Message.Length > 1200)
            return BadRequest(CreateErrorResponse("DESKBUDDY_SPEECH_INVALID_TEXT", "읽을 문장을 1,200자 이내로 보내주세요."));

        var text = SecurityElement.Escape(request.Message.Trim());
        var ssml = $"""
            <speak version="1.0" xmlns="http://www.w3.org/2001/10/synthesis" xml:lang="ko-KR"><voice name="ko-KR-SunHiNeural">{text}</voice></speak>
            """;
        using var upstream = new HttpRequestMessage(HttpMethod.Post,
            $"https://{region}.tts.speech.microsoft.com/cognitiveservices/v1");
        upstream.Headers.Add("Ocp-Apim-Subscription-Key", settings.AzureSpeechKey);
        upstream.Headers.Add("X-Microsoft-OutputFormat", "raw-16khz-16bit-mono-pcm");
        upstream.Headers.UserAgent.ParseAdd("DeskBuddy/1.0");
        upstream.Content = new StringContent(ssml, Encoding.UTF8, "application/ssml+xml");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var client = clients.CreateClient("deskbuddy-speech");
            using var result = await client.SendAsync(upstream, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (result.StatusCode == HttpStatusCode.TooManyRequests)
                return StatusCode(429, CreateErrorResponse("DESKBUDDY_SPEECH_RATE_LIMITED", "Azure Speech 한도에 도달했습니다."));
            if (!result.IsSuccessStatusCode)
                return StatusCode(502, CreateErrorResponse("DESKBUDDY_SPEECH_UPSTREAM_ERROR", "Azure Speech 합성 요청이 실패했습니다."));

            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            await using var audio = await result.Content.ReadAsStreamAsync(deadline.Token);
            Response.ContentType = "application/octet-stream";
            Response.Headers.CacheControl = "no-store";
            HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            await audio.CopyToAsync(Response.Body, 4096, deadline.Token);
            return new EmptyResult();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (!Response.HasStarted)
                return StatusCode(504, CreateErrorResponse("DESKBUDDY_SPEECH_TIMEOUT", "Azure Speech 응답 시간이 초과됐습니다."));
            HttpContext.Abort();
            return new EmptyResult();
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            if (!Response.HasStarted)
                return StatusCode(502, CreateErrorResponse("DESKBUDDY_SPEECH_UPSTREAM_ERROR", "Azure Speech에 연결하지 못했습니다."));
            HttpContext.Abort();
            return new EmptyResult();
        }
    }
}
