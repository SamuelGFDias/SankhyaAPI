using System.Net.Http.Headers;
using System.Text;

namespace SankhyaAPI.Client.Transport;

/// <summary>
/// Corpo <c>multipart/form-data</c> para as páginas <c>.mge</c> (<c>sessionUpload.mge</c>, <c>uploadAnexo.mge</c>), que
/// leem os campos de texto e o nome do arquivo em ISO-8859-1. O <see cref="MultipartFormDataContent"/> codificaria o nome
/// acentuado como <c>=?utf-8?B?...?=</c>, que o servidor grava literalmente.
/// </summary>
internal static class SankhyaMultipart
{
    private static readonly Encoding Latin1 = Encoding.Latin1;

    public static HttpContent Create(IReadOnlyList<KeyValuePair<string, string>> fields, string fileField, string fileName, ReadOnlyMemory<byte> content)
    {
        string boundary = "----sankhya" + Guid.NewGuid().ToString("N");
        using var buffer = new MemoryStream();
        foreach ((string name, string value) in fields)
            Write(buffer, $"--{boundary}\r\nContent-Disposition: form-data; name=\"{Safe(name)}\"\r\n\r\n{value}\r\n");

        Write(buffer, $"--{boundary}\r\nContent-Disposition: form-data; name=\"{Safe(fileField)}\"; filename=\"{Safe(fileName)}\"\r\n" +
                      "Content-Type: application/octet-stream\r\n\r\n");
        buffer.Write(content.Span);
        Write(buffer, $"\r\n--{boundary}--\r\n");

        var body = new ByteArrayContent(buffer.ToArray());
        body.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/form-data; boundary={boundary}");
        return body;
    }

    private static string Safe(string text) => text.Replace('"', '_').Replace('\r', '_').Replace('\n', '_');

    private static void Write(Stream stream, string text) => stream.Write(Latin1.GetBytes(text));
}
