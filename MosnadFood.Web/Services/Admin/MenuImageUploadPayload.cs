using System.Globalization;
using System.Net.Http.Headers;

namespace MosnadFood.Web.Services.Admin;

public sealed record MenuImageUploadPayload(
    byte[] Bytes,
    string FileName,
    string ContentType,
    double? CropX = null,
    double? CropY = null,
    double? CropWidth = null,
    double? CropHeight = null);

internal static class MenuImageMultipartFactory
{
    public static MultipartFormDataContent Build(MenuImageUploadPayload image, string? rowVersion = null)
    {
        ArgumentNullException.ThrowIfNull(image);

        var multipart = new MultipartFormDataContent();

        if (!string.IsNullOrWhiteSpace(rowVersion))
        {
            multipart.Add(new StringContent(rowVersion), "rowVersion");
        }

        if (image.CropX.HasValue && image.CropY.HasValue && image.CropWidth.HasValue && image.CropHeight.HasValue)
        {
            multipart.Add(new StringContent(image.CropX.Value.ToString("0.######", CultureInfo.InvariantCulture)), "cropX");
            multipart.Add(new StringContent(image.CropY.Value.ToString("0.######", CultureInfo.InvariantCulture)), "cropY");
            multipart.Add(new StringContent(image.CropWidth.Value.ToString("0.######", CultureInfo.InvariantCulture)), "cropWidth");
            multipart.Add(new StringContent(image.CropHeight.Value.ToString("0.######", CultureInfo.InvariantCulture)), "cropHeight");
        }

        var fileContent = new ByteArrayContent(image.Bytes);
        fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse(image.ContentType);
        multipart.Add(fileContent, "file", Path.GetFileName(image.FileName));

        return multipart;
    }
}
