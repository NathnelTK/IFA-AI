using System.IO.Compression;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml;
using IFA.Application.Common.Interfaces;
using IFA.Infrastructure.Configuration;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig;

namespace IFA.Infrastructure.Services
{
    public sealed class AssetContentExtractor : IAssetContentExtractor
    {
        private const int MaxCharacters = 250_000;
        private const string Presentation = "application/vnd.openxmlformats-officedocument.presentationml.presentation";
        private const string WordDocument = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        private readonly IImageOcrService _ocr;

        public static bool IsTextDocument(string contentType) => contentType is
            "application/pdf" or Presentation or WordDocument or "text/plain" or "text/markdown" or "text/vtt";

        public AssetContentExtractor(IImageOcrService ocr)
        {
            _ocr = ocr;
        }

        public async Task<string> ExtractAsync(
            Stream content,
            string contentType,
            string fileName,
            CancellationToken cancellationToken = default)
        {
            string text;
            if (contentType == "application/pdf")
            {
                await using var buffer = new MemoryStream();
                await content.CopyToAsync(buffer, cancellationToken);
                using var document = PdfDocument.Open(buffer.ToArray());
                var builder = new StringBuilder();
                foreach (var page in document.GetPages())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    builder.AppendLine(page.Text);
                    if (builder.Length >= MaxCharacters) break;
                }
                text = builder.ToString();
            }
            else if (contentType is Presentation or WordDocument)
            {
                text = ExtractOfficeText(content, contentType == WordDocument, cancellationToken);
            }
            else if (contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                text = await _ocr.ExtractTextAsync(content, contentType, cancellationToken);
            }
            else if (contentType is "text/plain" or "text/markdown" or "text/vtt")
            {
                using var reader = new StreamReader(content, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                var buffer = new char[16 * 1024];
                var builder = new StringBuilder();
                int read;
                while (builder.Length < MaxCharacters
                    && (read = await reader.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, MaxCharacters - builder.Length)), cancellationToken)) > 0)
                {
                    builder.Append(buffer, 0, read);
                }
                text = builder.ToString();
                if (text.Any(ch => char.IsControl(ch) && !char.IsWhiteSpace(ch)))
                    throw new InvalidOperationException("The uploaded document contains binary data, not readable text.");
                if (contentType == "text/vtt")
                {
                    var blocks = text.ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (blocks.Length == 0 || !blocks[0].StartsWith("WEBVTT", StringComparison.Ordinal))
                        throw new InvalidOperationException("The uploaded caption file is not WebVTT.");
                    var cues = new List<string>();
                    foreach (var block in blocks.Skip(1))
                    {
                        var lines = block.Split('\n');
                        if (lines[0].StartsWith("NOTE", StringComparison.Ordinal) || lines[0] is "STYLE" or "REGION") continue;
                        var timing = Array.FindIndex(lines, line => line.Contains("-->", StringComparison.Ordinal));
                        if (timing >= 0) cues.AddRange(lines.Skip(timing + 1));
                    }
                    text = string.Join('\n', cues);
                }
            }
            else
            {
                throw new NotSupportedException("Text extraction is not supported for this clean asset type.");
            }

            text = text.Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new InvalidOperationException("No readable text could be extracted from this asset.");
            }
            return text.Length <= MaxCharacters ? text : text[..MaxCharacters];
        }

        private static string ExtractOfficeText(Stream content, bool word, CancellationToken cancellationToken)
        {
            using var archive = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
            var builder = new StringBuilder();
            const long maxXmlBytes = 16 * 1024 * 1024;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = maxXmlBytes };
            var entries = archive.Entries.Where(entry => word ? entry.FullName == "word/document.xml" :
                    entry.FullName.StartsWith("ppt/slides/slide", StringComparison.Ordinal) && entry.FullName.EndsWith(".xml", StringComparison.Ordinal))
                .OrderBy(entry => entry.FullName.Length).ThenBy(entry => entry.FullName, StringComparer.Ordinal).ToList();
            if (entries.Count > 500 || entries.Sum(entry => entry.Length) > maxXmlBytes)
                throw new InvalidOperationException("The document exceeds the text extraction limit.");
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var stream = entry.Open();
                using var reader = XmlReader.Create(stream, settings);
                while (!reader.EOF && builder.Length < MaxCharacters)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "t")
                    {
                        var value = reader.ReadElementContentAsString();
                        if (!string.IsNullOrWhiteSpace(value)) builder.AppendLine(value);
                    }
                    else reader.Read();
                }
                if (builder.Length >= MaxCharacters) break;
            }
            return builder.ToString();
        }
    }

    public sealed class ImageOcrService : IImageOcrService
    {
        private readonly HttpClient _httpClient;
        private readonly OcrOptions _options;

        public ImageOcrService(HttpClient httpClient, IOptions<OcrOptions> options)
        {
            _httpClient = httpClient;
            _options = options.Value;
        }

        public async Task<string> ExtractTextAsync(
            Stream image,
            string contentType,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(_options.Endpoint))
            {
                throw new InvalidOperationException("Image OCR is not configured.");
            }
            using var request = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint);
            if (!string.IsNullOrWhiteSpace(_options.ApiKey))
            {
                request.Headers.TryAddWithoutValidation("X-API-Key", _options.ApiKey);
            }
            request.Content = new StreamContent(image);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadFromJsonAsync<OcrResponse>(cancellationToken: cancellationToken);
            return payload?.Text ?? string.Empty;
        }

        private sealed record OcrResponse(string Text);
    }
}
