using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SkiaSharp;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Media;
using MasnadFood.ApiTests.TestHost;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Entities;
using MasnadFood.EF.Data;

namespace MasnadFood.ApiTests;

public sealed class MenuImagesIntegrationTests
{
    private const string StrongPassword = "TestUser!123456";

    [Fact]
    public async Task ImageProcessingService_CropsResizesTo900x600WebpAndRejectsFakeOrOversizedContent()
    {
        var opts = Options.Create(new ImageStorageOptions());
        var processor = new SkiaImageProcessingService(opts);

        // 1) Valid 1200x1200 PNG -> cropped & resized to 900x600 WebP
        var pngBytes = CreateSampleImageBytes(1200, 1200, SKEncodedImageFormat.Png);
        await using var pngStream = new MemoryStream(pngBytes);
        var result = await processor.ValidateAndProcessAsync(
            pngStream,
            "image/png",
            new ImageCropRegion(0.1, 0.1, 0.8, 0.8),
            CancellationToken.None);

        Assert.Equal("image/webp", result.ContentType);
        Assert.Equal(".webp", result.FileExtension);
        Assert.Equal(900, result.Width);
        Assert.Equal(600, result.Height);

        using var skData = SKData.CreateCopy(result.Content);
        using var decoded = SKCodec.Create(skData);
        Assert.NotNull(decoded);
        Assert.Equal(SKEncodedImageFormat.Webp, decoded.EncodedFormat);
        Assert.Equal(900, decoded.Info.Width);
        Assert.Equal(600, decoded.Info.Height);

        // 2) Fake JPEG (plain text disguised as image/jpeg) -> rejected
        await using var fakeStream = new MemoryStream("not-really-an-image"u8.ToArray());
        var invalidEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            processor.ValidateAndProcessAsync(fakeStream, "image/jpeg", null, CancellationToken.None));
        Assert.Equal(ApiErrorCodes.ImageInvalidFormat, invalidEx.ErrorCode);

        // 3) Oversized (> 5 MB) -> rejected
        var tooLargeBytes = new byte[ImageUploadDefaults.MaxFileSizeBytes + 128];
        await using var tooLargeStream = new MemoryStream(tooLargeBytes);
        var tooLargeEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            processor.ValidateAndProcessAsync(tooLargeStream, "image/png", null, CancellationToken.None));
        Assert.Equal(ApiErrorCodes.ImageTooLarge, tooLargeEx.ErrorCode);
    }

    [Fact]
    public async Task CategoryAndItemImages_SupportAdminUploadReplaceRemoveConcurrencyAndMenuExposure()
    {
        var tempStorageRoot = Path.Combine(Path.GetTempPath(), $"masnad-img-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempStorageRoot);

        try
        {
            await using var factory = new MasnadFoodApiFactory(
                extraServices: services =>
                {
                    services.PostConfigure<ImageStorageOptions>(o =>
                    {
                        o.RootPath = tempStorageRoot;
                        o.PublicBaseUrl = "https://img.example.test";
                    });
                });

            await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
            await dbHelper.VerifySafeTestDatabaseAsync();

            var admin = await dbHelper.CreateTestUserAsync("adm_img", StrongPassword, true, false, RoleNames.Admin, RoleNames.Employee);
            var emp = await dbHelper.CreateTestUserAsync("emp_img", StrongPassword, true, false, RoleNames.Employee);

            using var client = factory.CreateClient();
            var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
            var empToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);

            // Create category & item
            var cat = await CreateCategoryAsync(client, adminToken, $"Cat_{Guid.NewGuid():N}"[..12]);
            dbHelper.TrackCategory(cat.Id);

            var item = await CreateItemAsync(client, adminToken, cat.Id, $"Item_{Guid.NewGuid():N}"[..12], 3000m);
            dbHelper.TrackItem(item.Id);

            var pngBytes = CreateSampleImageBytes(1000, 800, SKEncodedImageFormat.Png);
            var jpegBytes = CreateSampleImageBytes(1400, 900, SKEncodedImageFormat.Jpeg);

            // Employee forbidden from uploading images
            var empUpload = await UploadCategoryImageAsync(client, empToken, cat.Id, pngBytes, "image/png");
            Assert.Equal(HttpStatusCode.Forbidden, empUpload.StatusCode);

            // Admin uploads category image
            var catImgResp1 = await UploadCategoryImageAsync(client, adminToken, cat.Id, pngBytes, "image/png");
            Assert.Equal(HttpStatusCode.OK, catImgResp1.StatusCode);
            var catWithImg1 = (await catImgResp1.Content.ReadFromJsonAsync<FoodCategoryDto>(ContractJsonSerializerOptions.Default))!;
            Assert.NotNull(catWithImg1.ImageUrl);
            Assert.StartsWith("https://img.example.test/api/v1/media/categories/", catWithImg1.ImageUrl, StringComparison.Ordinal);

            var catRelPath1 = ExtractRelativeMediaPath(catWithImg1.ImageUrl);
            Assert.True(File.Exists(Path.Combine(tempStorageRoot, catRelPath1.Replace('/', Path.DirectorySeparatorChar))));

            // Public GET /api/v1/media serves the WebP anonymously & rejects traversal
            var mediaRes = await client.GetAsync($"/api/v1/media/{catRelPath1}");
            Assert.Equal(HttpStatusCode.OK, mediaRes.StatusCode);
            Assert.Equal("image/webp", mediaRes.Content.Headers.ContentType!.MediaType);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/media/categories/..%2fsecret.webp")).StatusCode);

            // Replace category image -> old file removed, new unique filename saved
            var catImgResp2 = await UploadCategoryImageAsync(client, adminToken, cat.Id, jpegBytes, "image/jpeg");
            Assert.Equal(HttpStatusCode.OK, catImgResp2.StatusCode);
            var catWithImg2 = (await catImgResp2.Content.ReadFromJsonAsync<FoodCategoryDto>(ContractJsonSerializerOptions.Default))!;
            var catRelPath2 = ExtractRelativeMediaPath(catWithImg2.ImageUrl!);
            Assert.NotEqual(catRelPath1, catRelPath2);
            Assert.False(File.Exists(Path.Combine(tempStorageRoot, catRelPath1.Replace('/', Path.DirectorySeparatorChar))));
            Assert.True(File.Exists(Path.Combine(tempStorageRoot, catRelPath2.Replace('/', Path.DirectorySeparatorChar))));

            // Item upload with stale RowVersion fails 409
            var staleItemUpload = await UploadItemImageAsync(client, adminToken, item.Id, "AAAAAAAAF9E=", pngBytes, "image/png");
            Assert.Equal(HttpStatusCode.Conflict, staleItemUpload.StatusCode);

            // Item upload with valid RowVersion succeeds -> returns fresh RowVersion & ImageUrl
            var itemImgResp = await UploadItemImageAsync(client, adminToken, item.Id, item.RowVersion, jpegBytes, "image/jpeg");
            Assert.Equal(HttpStatusCode.OK, itemImgResp.StatusCode);
            var itemWithImg = (await itemImgResp.Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
            Assert.NotNull(itemWithImg.ImageUrl);
            Assert.NotEqual(item.RowVersion, itemWithImg.RowVersion);
            var itemRelPath = ExtractRelativeMediaPath(itemWithImg.ImageUrl);
            Assert.True(File.Exists(Path.Combine(tempStorageRoot, itemRelPath.Replace('/', Path.DirectorySeparatorChar))));

            // Active employee menu exposes both Category ImageUrl and Item ImageUrl
            var menuReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/food-items/menu");
            menuReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", empToken);
            var menuRes = await client.SendAsync(menuReq);
            Assert.Equal(HttpStatusCode.OK, menuRes.StatusCode);
            var activeMenu = (await menuRes.Content.ReadFromJsonAsync<ActiveMenuResponseDto>(ContractJsonSerializerOptions.Default))!;
            var group = activeMenu.Categories.Single(c => c.CategoryId == cat.Id);
            Assert.Equal(catWithImg2.ImageUrl, group.ImageUrl);
            Assert.Equal(itemWithImg.ImageUrl, group.Items.Single(i => i.Id == item.Id).ImageUrl);

            // Verify only relative path (never URL or bytes) is stored in SQL Server
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var dbItem = await db.FoodItems.FindAsync(item.Id);
                Assert.Equal(itemRelPath, dbItem!.ImagePath);
            }

            // Remove item image -> clears ImageUrl & deletes disk file
            var rmItemReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/food-items/{item.Id}/image?rowVersion={Uri.EscapeDataString(itemWithImg.RowVersion)}");
            rmItemReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            var rmItemRes = await client.SendAsync(rmItemReq);
            Assert.Equal(HttpStatusCode.OK, rmItemRes.StatusCode);
            var itemRemoved = (await rmItemRes.Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
            Assert.Null(itemRemoved.ImageUrl);
            Assert.False(File.Exists(Path.Combine(tempStorageRoot, itemRelPath.Replace('/', Path.DirectorySeparatorChar))));

            // Remove category image
            var rmCatReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/food-categories/{cat.Id}/image");
            rmCatReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            var rmCatRes = await client.SendAsync(rmCatReq);
            Assert.Equal(HttpStatusCode.OK, rmCatRes.StatusCode);
            Assert.Null((await rmCatRes.Content.ReadFromJsonAsync<FoodCategoryDto>(ContractJsonSerializerOptions.Default))!.ImageUrl);
            Assert.False(File.Exists(Path.Combine(tempStorageRoot, catRelPath2.Replace('/', Path.DirectorySeparatorChar))));
        }
        finally
        {
            if (Directory.Exists(tempStorageRoot))
            {
                Directory.Delete(tempStorageRoot, recursive: true);
            }
        }
    }

    private static string ExtractRelativeMediaPath(string url) =>
        url.Split("/api/v1/media/", StringSplitOptions.None)[1];

    private static byte[] CreateSampleImageBytes(int width, int height, SKEncodedImageFormat format)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(new SKColor(231, 20, 103));
        using var image = SKImage.FromBitmap(bmp);
        using var encoded = image.Encode(format, 90);
        return encoded.ToArray();
    }

    private static async Task<string> LoginTokenAsync(HttpClient client, string username, string password)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequestDto(username, password), ContractJsonSerializerOptions.Default);
        resp.EnsureSuccessStatusCode();
        var body = (await resp.Content.ReadFromJsonAsync<LoginResponseDto>(ContractJsonSerializerOptions.Default))!;
        return body.AccessToken;
    }

    private static async Task<FoodCategoryDto> CreateCategoryAsync(HttpClient client, string token, string name)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/food-categories")
        {
            Content = JsonContent.Create(new CreateFoodCategoryRequestDto(name), options: ContractJsonSerializerOptions.Default)
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<FoodCategoryDto>(ContractJsonSerializerOptions.Default))!;
    }

    private static async Task<FoodItemDto> CreateItemAsync(HttpClient client, string token, int categoryId, string name, decimal price)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/food-items")
        {
            Content = JsonContent.Create(new CreateFoodItemRequestDto(categoryId, name, "صحن", price, true), options: ContractJsonSerializerOptions.Default)
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
    }

    private static Task<HttpResponseMessage> UploadCategoryImageAsync(HttpClient client, string token, int categoryId, byte[] bytes, string contentType)
    {
        var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        form.Add(content, "file", "upload.png");

        var req = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/food-categories/{categoryId}/image") { Content = form };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(req);
    }

    private static Task<HttpResponseMessage> UploadItemImageAsync(HttpClient client, string token, int itemId, string rowVersion, byte[] bytes, string contentType)
    {
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(rowVersion), "rowVersion");
        form.Add(new StringContent("0.1"), "cropX");
        form.Add(new StringContent("0.1"), "cropY");
        form.Add(new StringContent("0.8"), "cropWidth");
        form.Add(new StringContent("0.8"), "cropHeight");
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        form.Add(content, "file", "item.png");

        var req = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/food-items/{itemId}/image") { Content = form };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(req);
    }
}
