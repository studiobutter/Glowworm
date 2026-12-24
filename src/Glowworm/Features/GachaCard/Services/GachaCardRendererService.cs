using Glowworm.Features.Codec;
using Glowworm.Features.GachaCard.Models;
using Glowworm.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.ViewManagement;
using Color = Windows.UI.Color;

namespace Glowworm.Features.GachaCard.Services;

/// <summary>
/// Renders a <see cref="GachaCardData"/> payload onto a 2560x1440 master Win2D canvas,
/// scales to preview (720x405) or export resolutions (1440p/1080p/720p), and exports PNG/JPEG/WebP.
/// </summary>
public sealed class GachaCardRendererService
{
    public const int MasterWidth = 2560;
    public const int MasterHeight = 1440;
    public const int PreviewWidth = 720;
    public const int PreviewHeight = 405;

    private readonly ILogger<GachaCardRendererService> _logger;

    public GachaCardRendererService(ILogger<GachaCardRendererService> logger)
    {
        _logger = logger;
    }

    public static (int Width, int Height) GetDimensions(GachaCardResolution resolution) => resolution switch
    {
        GachaCardResolution.P1440 => (2560, 1440),
        GachaCardResolution.P1080 => (1920, 1080),
        GachaCardResolution.P720 => (1280, 720),
        _ => (2560, 1440),
    };

    /// <summary>
    /// Renders the card and returns encoded PNG bytes at the requested dimensions (used for preview & clipboard).
    /// </summary>
    public async Task<byte[]> RenderToPngBytesAsync(
        GachaCardData data,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        using var target = await RenderToTargetAsync(data, width, height, opaqueBackground: false, cancellationToken).ConfigureAwait(false);
        using var stream = new InMemoryRandomAccessStream();
        await target.SaveAsync(stream, CanvasBitmapFileFormat.Png).AsTask(cancellationToken).ConfigureAwait(false);
        stream.Seek(0);
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size).AsTask(cancellationToken).ConfigureAwait(false);
        byte[] bytes = new byte[stream.Size];
        reader.ReadBytes(bytes);
        return bytes;
    }

    /// <summary>
    /// Renders the card at the requested resolution and copies it to the Windows clipboard as a PNG bitmap.
    /// </summary>
    public async Task CopyToClipboardAsync(
        GachaCardData data,
        GachaCardResolution resolution,
        CancellationToken cancellationToken = default)
    {
        var (w, h) = GetDimensions(resolution);
        using var target = await RenderToTargetAsync(data, w, h, opaqueBackground: false, cancellationToken).ConfigureAwait(false);
        var ras = new InMemoryRandomAccessStream();
        await target.SaveAsync(ras, CanvasBitmapFileFormat.Png).AsTask(cancellationToken).ConfigureAwait(false);
        ras.Seek(0);
        ClipboardHelper.SetBitmap(ras);
    }

    /// <summary>
    /// Renders and saves the card to disk in PNG, JPEG, or WebP format.
    /// </summary>
    public async Task SaveToFileAsync(
        GachaCardData data,
        GachaCardResolution resolution,
        GachaCardExportFormat format,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        var (w, h) = GetDimensions(resolution);
        bool opaque = format == GachaCardExportFormat.Jpeg;
        using var target = await RenderToTargetAsync(data, w, h, opaque, cancellationToken).ConfigureAwait(false);

        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        switch (format)
        {
            case GachaCardExportFormat.Png:
                await using (var fs = File.Create(outputPath))
                {
                    await ImageSaver.SaveAsPngAsync(target, fs, Starward.Codec.ICC.ColorPrimaries.BT709).ConfigureAwait(false);
                }
                break;

            case GachaCardExportFormat.Jpeg:
                await using (var fs = File.Create(outputPath))
                {
                    using var ras = fs.AsRandomAccessStream();
                    await target.SaveAsync(ras, CanvasBitmapFileFormat.Jpeg, 0.95f).AsTask(cancellationToken).ConfigureAwait(false);
                }
                break;

            case GachaCardExportFormat.Webp:
                byte[] bgraBytes = target.GetPixelBytes();
                await Task.Run(async () =>
                {
                    using var img = SixLabors.ImageSharp.Image.LoadPixelData<Bgra32>(bgraBytes, w, h);
                    await img.SaveAsWebpAsync(outputPath, new WebpEncoder { Quality = 95 }, cancellationToken).ConfigureAwait(false);
                }, cancellationToken).ConfigureAwait(false);
                break;

            default:
                throw new NotSupportedException($"Unsupported export format: {format}");
        }
    }

    private async Task<CanvasRenderTarget> RenderToTargetAsync(
        GachaCardData data,
        int targetWidth,
        int targetHeight,
        bool opaqueBackground,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        cancellationToken.ThrowIfCancellationRequested();

        CanvasDevice device = CanvasDevice.GetSharedDevice();

        // Preload all referenced bitmaps asynchronously before opening the drawing session
        var assets = await LoadAssetsAsync(device, data, cancellationToken).ConfigureAwait(false);
        try
        {
            using var masterScene = new CanvasRenderTarget(
                device,
                MasterWidth,
                MasterHeight,
                96,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                CanvasAlphaMode.Premultiplied);

            using (var ds = masterScene.CreateDrawingSession())
            {
                ds.Clear(opaqueBackground ? Color.FromArgb(255, 21, 26, 56) : Colors.Transparent);
                ds.Antialiasing = CanvasAntialiasing.Antialiased;
                ds.TextAntialiasing = CanvasTextAntialiasing.Grayscale;

                DrawBackgroundAndArtwork(ds, device, data, assets, opaqueBackground);
            }

            using var masterFinal = new CanvasRenderTarget(
                device,
                MasterWidth,
                MasterHeight,
                96,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                CanvasAlphaMode.Premultiplied);

            using (var ds = masterFinal.CreateDrawingSession())
            {
                ds.Clear(opaqueBackground ? Color.FromArgb(255, 21, 26, 56) : Colors.Transparent);
                ds.Antialiasing = CanvasAntialiasing.Antialiased;
                ds.TextAntialiasing = CanvasTextAntialiasing.Grayscale;

                using var cardClip = CanvasGeometry.CreateRoundedRectangle(device, 0, 0, MasterWidth, MasterHeight, 40, 40);
                using (ds.CreateLayer(1f, cardClip))
                {
                    ds.DrawImage(masterScene);
                    DrawCardOverlay(ds, device, masterScene, data, assets);
                }
            }

            if (targetWidth == MasterWidth && targetHeight == MasterHeight)
            {
                var copy = new CanvasRenderTarget(
                    device,
                    MasterWidth,
                    MasterHeight,
                    96,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    CanvasAlphaMode.Premultiplied);
                using var copyDs = copy.CreateDrawingSession();
                copyDs.DrawImage(masterFinal);
                return copy;
            }

            var scaled = new CanvasRenderTarget(
                device,
                targetWidth,
                targetHeight,
                96,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                CanvasAlphaMode.Premultiplied);
            using (var ds = scaled.CreateDrawingSession())
            {
                ds.Clear(Colors.Transparent);
                ds.DrawImage(
                    masterFinal,
                    new Rect(0, 0, targetWidth, targetHeight),
                    new Rect(0, 0, MasterWidth, MasterHeight),
                    1f,
                    CanvasImageInterpolation.HighQualityCubic);
            }

            return scaled;
        }
        finally
        {
            assets.Dispose();
        }
    }

    #region Master Layout Drawing

    private void DrawBackgroundAndArtwork(
        CanvasDrawingSession ds,
        CanvasDevice device,
        GachaCardData data,
        LoadedCardAssets assets,
        bool opaqueBackground)
    {
        using var cardClip = opaqueBackground
            ? CanvasGeometry.CreateRectangle(device, 0, 0, MasterWidth, MasterHeight)
            : CanvasGeometry.CreateRoundedRectangle(device, 0, 0, MasterWidth, MasterHeight, 40, 40);

        using (ds.CreateLayer(1f, cardClip))
        {
            DrawCardBackground(ds, device, data);
            DrawMainArtwork(ds, data, assets);

            if (data.Game == GachaCardGame.GenshinBeyond && data.BannerType != 1000)
            {
                // Soft dark divider behind right-hand stats on Miliastra Limited
                DrawBlurredBlob(ds, new Rect(1244, -69, 1352, 1578), Color.FromArgb(220, 20, 25, 57), 75f);
            }
        }
    }

    private void DrawCardOverlay(
        CanvasDrawingSession ds,
        CanvasDevice device,
        CanvasRenderTarget sceneBackground,
        GachaCardData data,
        LoadedCardAssets assets)
    {
        switch (data.Game)
        {
            case GachaCardGame.Genshin:
                DrawGenshinOverlay(ds, device, sceneBackground, data, assets);
                break;
            case GachaCardGame.GenshinBeyond:
                DrawGenshinBeyondOverlay(ds, device, data, assets);
                break;
            case GachaCardGame.StarRail:
                DrawStarRailOverlay(ds, device, sceneBackground, data, assets);
                break;
            case GachaCardGame.ZZZ:
                DrawZzzOverlay(ds, device, data, assets);
                break;
        }
    }

    private static void DrawCardBackground(CanvasDrawingSession ds, CanvasDevice device, GachaCardData data)
    {
        var (c1, c2, c3) = ResolvePaletteColors(data);
        if (data.BackgroundMode == GachaCardBackgroundMode.Solid)
        {
            ds.FillRectangle(0, 0, MasterWidth, MasterHeight, c1);
            return;
        }

        // CSS linear-gradient(252.44deg, c1 0%, c2 50%, c3 100%)
        // 252.44 deg points from top-right to bottom-left
        float angleRad = 252.44f * MathF.PI / 180f;
        Vector2 dir = new(MathF.Sin(angleRad), -MathF.Cos(angleRad));
        Vector2 center = new(MasterWidth / 2f, MasterHeight / 2f);
        float halfSpan = (MathF.Abs(dir.X) * MasterWidth + MathF.Abs(dir.Y) * MasterHeight) / 2f;

        using var brush = new CanvasLinearGradientBrush(device, new[]
        {
            new CanvasGradientStop { Position = 0.0f, Color = c1 },
            new CanvasGradientStop { Position = 0.5f, Color = c2 },
            new CanvasGradientStop { Position = 1.0f, Color = c3 },
        })
        {
            StartPoint = center - dir * halfSpan,
            EndPoint = center + dir * halfSpan,
        };

        ds.FillRectangle(0, 0, MasterWidth, MasterHeight, brush);
    }

    private static void DrawMainArtwork(CanvasDrawingSession ds, GachaCardData data, LoadedCardAssets assets)
    {
        var splash = assets.FeaturedSplash;
        if (splash is null)
        {
            return;
        }

        double imgW = splash.Size.Width;
        double imgH = splash.Size.Height;
        if (imgW <= 0 || imgH <= 0)
        {
            return;
        }

        switch (data.Game)
        {
            case GachaCardGame.Genshin:
                if (data.FeaturedPull?.IsWeapon == true)
                {
                    DrawImageAspectFit(ds, splash, new Rect(110, 120, 1120, 1120));
                }
                else
                {
                    // UI_Gacha_AvatarImg is 2048x1024; CSS places it at (-1024, -176, 3584, 1792)
                    DrawImageAspectFill(ds, splash, new Rect(-1024, -176, 3584, 1792));
                }
                break;

            case GachaCardGame.GenshinBeyond:
                if (data.BannerType == 1000)
                {
                    DrawImageAspectFit(ds, splash, new Rect(72, 157, 1280, 1280));
                }
                else
                {
                    DrawImageAspectFill(ds, splash, new Rect(0, 0, 1440, 1440));
                }
                break;

            case GachaCardGame.StarRail:
                if (data.FeaturedPull?.IsWeapon == true)
                {
                    var frameRect = new Rect(1372, 60, 904, 1260);
                    ds.FillRectangle(new Rect(frameRect.X - 6, frameRect.Y - 6, frameRect.Width + 12, frameRect.Height + 12), Color.FromArgb(240, 235, 240, 248));
                    DrawImageAspectFill(ds, splash, frameRect);
                }
                else
                {
                    DrawImageAspectFit(ds, splash, new Rect(776, -380, 2200, 2200));
                }
                break;

            case GachaCardGame.ZZZ:
                if (data.FeaturedPull?.IsBangboo == true)
                {
                    DrawImageAspectFit(ds, splash, new Rect(1425, 172, 1024, 1024));
                }
                else if (data.FeaturedPull?.IsWeapon == true)
                {
                    DrawImageAspectFit(ds, splash, new Rect(1516, 320, 800, 800));
                }
                else
                {
                    var layout = data.FeaturedPull?.ZZZLayout ?? ZZZAgentLayoutConfig.CreateDefaultFallback();
                    double scale = layout.Scale > 0 ? layout.Scale : 1.0;
                    double drawW = imgW * scale;
                    double drawH = imgH * scale;
                    double centerX = (MasterWidth / 2.0) + layout.OffsetX;
                    double centerY = (MasterHeight / 2.0) + layout.OffsetY;
                    var dest = new Rect(centerX - drawW / 2.0, centerY - drawH / 2.0, drawW, drawH);
                    ds.DrawImage(splash, dest, new Rect(0, 0, imgW, imgH), 1f, CanvasImageInterpolation.HighQualityCubic);
                }
                break;
        }
    }

    private void DrawGenshinOverlay(
        CanvasDrawingSession ds,
        CanvasDevice device,
        CanvasRenderTarget sceneBackground,
        GachaCardData data,
        LoadedCardAssets assets)
    {
        // Frosted glass Data_BG panel
        DrawFrostedPanel(ds, device, sceneBackground, new Rect(1319, 55, 1186, 1330), 82, 82, 82, 82);

        Color gold = Color.FromArgb(255, 255, 231, 152);
        Color starGold = Color.FromArgb(255, 253, 206, 51);

        DrawUserData(ds, device, data, assets, 1378, 110, gold, rightAligned: false);
        DrawBannerTitle(ds, data.BannerName, data.CustomFontFamily, 1378, 271, 1050, CanvasHorizontalAlignment.Left);

        bool isRateUp = data.Game.IsRateUpBanner(data.BannerType);
        DrawPityBar(ds, data, 1378, 433, 1050, gold, isRateUp, rightAlignedHeader: false);

        DrawStatGrid(
            ds,
            data,
            1378,
            630,
            col2Offset: 579,
            row2Offset: 214.5f,
            colWidth: 329,
            topLabel: $"AVG {data.TopRarityRank} ★ STATS",
            midLabel: $"AVG {data.MidRarityRank} ★ STATS",
            rightAligned: false,
            subMultiplier: 160);

        DrawGenshinRecentPulls(ds, device, data, assets, 1375, 1061, useFourStarFrame: false);

        // Featured latest 5★ pull bottom-left
        if (data.FeaturedPull is { } featured)
        {
            DrawSoftShadow(ds, device, new Rect(-200, 960, 1450, 520));
            DrawFeaturedBottomBlock(
                ds,
                device,
                data,
                featured,
                x: 63,
                topY: 1023,
                maxWidth: 1180,
                accentColor: gold,
                starColor: starGold,
                showPill: isRateUp,
                rightAligned: false);
        }

        DrawWatermarkLogo(ds, assets.Logo, 2372, 1261);
    }

    private void DrawGenshinBeyondOverlay(
        CanvasDrawingSession ds,
        CanvasDevice device,
        GachaCardData data,
        LoadedCardAssets assets)
    {
        bool isStandard = data.BannerType == 1000;
        Color accent = isStandard ? Color.FromArgb(255, 221, 152, 255) : Color.FromArgb(255, 255, 231, 152);
        Color starColor = isStandard ? Color.FromArgb(255, 170, 0, 255) : Color.FromArgb(255, 253, 206, 51);

        DrawUserData(ds, device, data, assets, 2089, 110, accent, rightAligned: true);
        DrawBannerTitle(ds, data.BannerName, data.CustomFontFamily, 1378, 284, 1050, CanvasHorizontalAlignment.Right);
        DrawPityBar(ds, data, 1378, 434, 1050, accent, isRateUp: false, rightAlignedHeader: true);

        DrawStatGrid(
            ds,
            data,
            1589,
            630,
            col2Offset: 558,
            row2Offset: 214f,
            colWidth: 281,
            topLabel: $"AVG {data.TopRarityRank} ★ STATS",
            midLabel: $"AVG {data.MidRarityRank} ★ STATS",
            rightAligned: true,
            subMultiplier: 160);

        DrawGenshinRecentPulls(ds, device, data, assets, 1375, 1061, useFourStarFrame: isStandard);

        if (data.FeaturedPull is { } featured)
        {
            DrawSoftShadow(ds, device, new Rect(-200, 960, 1450, 520));
            DrawFeaturedBottomBlock(
                ds,
                device,
                data,
                featured,
                x: 72,
                topY: 1004,
                maxWidth: 1180,
                accentColor: accent,
                starColor: starColor,
                showPill: false,
                rightAligned: false);
        }

        DrawWatermarkLogo(ds, assets.Logo, 2408, 1314);
    }

    private void DrawStarRailOverlay(
        CanvasDrawingSession ds,
        CanvasDevice device,
        CanvasRenderTarget sceneBackground,
        GachaCardData data,
        LoadedCardAssets assets)
    {
        bool isLightCone = data.BannerType is 12 or 22;
        bool isRateUp = data.Game.IsRateUpBanner(data.BannerType);
        Color gold = Color.FromArgb(255, 255, 231, 152);
        Color starGold = Color.FromArgb(255, 253, 206, 51);

        DrawFrostedPanel(ds, device, sceneBackground, new Rect(0, 0, 1210, 1440), 0, 82, 82, 0);

        float uiX = isLightCone ? 74f : 77f;
        float userY = isLightCone ? 60f : 74f;
        float bannerY = isLightCone ? 221f : 253f;
        float pityY = isLightCone ? 383f : 453f;
        float statY = isLightCone ? 580f : 672f;
        float recentY = isLightCone ? 1106f : 1116f;

        DrawUserData(ds, device, data, assets, uiX, userY, gold, rightAligned: false);
        DrawBannerTitle(ds, data.BannerName, data.CustomFontFamily, uiX, bannerY, 1050, CanvasHorizontalAlignment.Left);
        DrawPityBar(ds, data, uiX, pityY, 1050, gold, isRateUp, rightAlignedHeader: false);

        DrawStatGrid(
            ds,
            data,
            uiX,
            statY,
            col2Offset: 509f,
            row2Offset: 207f,
            colWidth: 300,
            topLabel: $"AVG {data.TopRarityRank} ★ STATS",
            midLabel: $"AVG {data.MidRarityRank} ★ STATS",
            rightAligned: false,
            subMultiplier: 160);

        DrawStarRailRecentPulls(ds, device, data, assets, uiX, recentY);

        if (data.FeaturedPull is { } featured)
        {
            DrawSoftShadow(ds, device, new Rect(1300, 960, 1400, 520));
            DrawFeaturedBottomBlock(
                ds,
                device,
                data,
                featured,
                x: 1300,
                topY: 1018,
                maxWidth: 1182,
                accentColor: gold,
                starColor: starGold,
                showPill: isRateUp,
                rightAligned: true);
        }

        DrawWatermarkLogo(ds, assets.Logo, 1080, 1317);
    }

    private void DrawZzzOverlay(
        CanvasDrawingSession ds,
        CanvasDevice device,
        GachaCardData data,
        LoadedCardAssets assets)
    {
        Color gold = Color.FromArgb(255, 255, 231, 152);
        bool isRateUp = data.Game.IsRateUpBanner(data.BannerType);

        DrawUserData(ds, device, data, assets, 78, 59, gold, rightAligned: false);

        // Banner Pill top-right of left column
        DrawZzzBannerPill(ds, data.BannerName, data.CustomFontFamily, 902, 82, 278, 48);

        if (data.FeaturedPull is { } featured)
        {
            string featuredName = string.IsNullOrWhiteSpace(featured.Name) ? "—" : featured.Name;
            DrawAutoFitText(
                ds,
                featuredName,
                ResolveFont(data.CustomFontFamily, "Dosis"),
                128f,
                FontWeightBold,
                new Rect(78, 210, 1100, 162),
                Colors.White,
                CanvasHorizontalAlignment.Left);

            // S-Rank icon + pity + pulls + tilted pill + date
            if (assets.ZzzRankIcon is not null)
            {
                ds.DrawImage(assets.ZzzRankIcon, new Rect(78, 384, 82, 78), new Rect(0, 0, assets.ZzzRankIcon.Size.Width, assets.ZzzRankIcon.Size.Height));
            }

            string pityText = featured.Pity.ToString(CultureInfo.InvariantCulture);
            using var pityLayout = CreateTextLayout(ds, pityText, ResolveFont(data.CustomFontFamily, "Dosis"), 100f, FontWeightExtraBold, 220, 126);
            ds.DrawTextLayout(pityLayout, 182, 348, gold);
            float afterPityX = 182 + (float)pityLayout.LayoutBounds.Width + 14f;

            using var pullsLayout = CreateTextLayout(ds, "pulls", ResolveFont(data.CustomFontFamily, "Dosis"), 40f, FontWeightMedium, 160, 60);
            ds.DrawTextLayout(pullsLayout, afterPityX, 404, gold);
            float nextX = afterPityX + (float)pullsLayout.LayoutBounds.Width + 24f;

            if (isRateUp && TryGetOutcomeLabel(featured.Outcome, out string pillLabel))
            {
                DrawTiltedStatusPill(ds, pillLabel, ResolveFont(data.CustomFontFamily, "Dosis"), nextX, 392, -6.84f);
                nextX += 245f;
            }

            string dateText = featured.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            using var dateLayout = CreateTextLayout(ds, dateText, ResolveFont(data.CustomFontFamily, "Dosis"), 32f, FontWeightMedium, 220, 44);
            ds.DrawTextLayout(dateLayout, nextX, 418, Color.FromArgb(204, 255, 255, 255));
        }
        else
        {
            DrawAutoFitText(
                ds,
                data.BannerName,
                ResolveFont(data.CustomFontFamily, "Dosis"),
                110f,
                FontWeightBold,
                new Rect(78, 220, 1100, 150),
                Colors.White,
                CanvasHorizontalAlignment.Left);
        }

        // Inside DrawZzzOverlay:
        DrawPityBar(ds, data, 78, 496, 1102, gold, isRateUp, rightAlignedHeader: false); // was y: 462
        DrawStatGrid(
            ds,
            data,
            78,
            700, // was y: 665
            col2Offset: 500f,
            row2Offset: 214f,
            colWidth: 320,
            topLabel: "AVG 5 ★ STATS",
            midLabel: "AVG 4 ★ STATS",
            rightAligned: false,
            subMultiplier: 160);

        DrawZzzRecentPulls(ds, device, data, assets, 81, 1094);
        DrawWatermarkLogo(ds, assets.Logo, 2404, 1307);
    }

    #endregion

    #region Shared Components

    private void DrawFrostedPanel(
        CanvasDrawingSession ds,
        CanvasDevice device,
        CanvasRenderTarget sceneBackground,
        Rect rect,
        float topLeftRadius,
        float topRightRadius,
        float bottomRightRadius,
        float bottomLeftRadius)
    {
        using var geometry = CreateSelectiveRoundedRect(device, rect, topLeftRadius, topRightRadius, bottomRightRadius, bottomLeftRadius);
        using (ds.CreateLayer(1f, geometry))
        {
            using var blur = new GaussianBlurEffect
            {
                Source = sceneBackground,
                BlurAmount = 60f,
                BorderMode = EffectBorderMode.Hard,
            };
            ds.DrawImage(blur);
            ds.FillGeometry(geometry, Color.FromArgb(140, 5, 29, 52));
        }

        ds.DrawGeometry(geometry, Color.FromArgb(51, 255, 255, 255), 1.5f);
    }

    private void DrawUserData(
        CanvasDrawingSession ds,
        CanvasDevice device,
        GachaCardData data,
        LoadedCardAssets assets,
        float x,
        float y,
        Color textColor,
        bool rightAligned)
    {
        bool showPfp = data.ShowProfilePicture;
        bool showUid = data.ShowUid;
        string displayName = string.IsNullOrWhiteSpace(data.Username) ? "Player" : data.Username.Trim();
        string uidText = data.Uid > 0 ? data.Uid.ToString(CultureInfo.InvariantCulture) : string.Empty;

        string font = ResolveFont(data.CustomFontFamily, "Momo Trust Sans");

        if (!rightAligned)
        {
            float textX = x;
            if (showPfp)
            {
                DrawProfileAvatarCircle(ds, device, assets.ProfileAvatar, x, y);
                textX = x + 143f;
            }

            float nameY = showUid ? y + 29f : y + 40f;
            using var nameLayout = CreateTextLayout(ds, displayName, font, 40f, FontWeightNormal, 700, 54);
            ds.DrawTextLayout(nameLayout, textX, nameY, textColor);

            if (showUid && !string.IsNullOrEmpty(uidText))
            {
                using var uidLayout = CreateTextLayout(ds, uidText, font, 36f, FontWeightNormal, 500, 48);
                ds.DrawTextLayout(uidLayout, textX, y + 81f, textColor);
            }
        }
        else
        {
            float rightEdge = 2428f;
            float textRight = rightEdge;
            if (showPfp)
            {
                DrawProfileAvatarCircle(ds, device, assets.ProfileAvatar, rightEdge - 124f, y);
                textRight = rightEdge - 143f;
            }

            float nameY = showUid ? y + 29f : y + 40f;
            using var nameLayout = CreateTextLayout(ds, displayName, font, 40f, FontWeightNormal, 700, 54, CanvasHorizontalAlignment.Right);
            ds.DrawTextLayout(nameLayout, textRight - 700f, nameY, textColor);

            if (showUid && !string.IsNullOrEmpty(uidText))
            {
                using var uidLayout = CreateTextLayout(ds, uidText, font, 36f, FontWeightNormal, 500, 48, CanvasHorizontalAlignment.Right);
                ds.DrawTextLayout(uidLayout, textRight - 500f, y + 81f, textColor);
            }
        }
    }

    private static void DrawProfileAvatarCircle(CanvasDrawingSession ds, CanvasDevice device, CanvasBitmap? avatar, float x, float y)
    {
        ds.FillCircle(x + 62f, y + 62f, 62f, Color.FromArgb(255, 217, 217, 217));
        ds.FillCircle(x + 62f, y + 62f, 55f, Color.FromArgb(255, 56, 56, 56));

        if (avatar is not null)
        {
            using var clip = CanvasGeometry.CreateCircle(device, x + 62f, y + 62f, 55f);
            using (ds.CreateLayer(1f, clip))
            {
                DrawImageAspectFill(ds, avatar, new Rect(x + 7f, y + 7f, 110, 110));
            }
        }
    }

    private static void DrawBannerTitle(
        CanvasDrawingSession ds,
        string bannerName,
        string? customFont,
        float x,
        float y,
        float maxWidth,
        CanvasHorizontalAlignment alignment)
    {
        DrawAutoFitText(
            ds,
            bannerName,
            ResolveFont(customFont, "Dosis"),
            128f,
            FontWeightExtraBold,
            new Rect(x, y, maxWidth, 162),
            Colors.White,
            alignment);
    }

    private static void DrawPityBar(
        CanvasDrawingSession ds,
        GachaCardData data,
        float x,
        float y,
        float width,
        Color fillColor,
        bool isRateUp,
        bool rightAlignedHeader)
    {
        string displayFont = ResolveFont(data.CustomFontFamily, "Momo Trust Display");
        string sansFont = ResolveFont(data.CustomFontFamily, "Momo Trust Sans");
        string pityNumber = data.CurrentPity.ToString(CultureInfo.InvariantCulture);

        if (!rightAlignedHeader)
        {
            using var numLayout = CreateTextLayout(ds, pityNumber, displayFont, 80f, FontWeightNormal, 220, 104);
            ds.DrawTextLayout(numLayout, x, y, Colors.White);

            float suffixX = x + (float)numLayout.LayoutBounds.Width + 16f;
            string suffix = isRateUp ? $"/ {data.MaxPity} pity" : "pity";
            using var suffixLayout = CreateTextLayout(ds, suffix, sansFont, 36f, FontWeightNormal, 260, 48);
            ds.DrawTextLayout(suffixLayout, suffixX, y + 42f, Color.FromArgb(153, 255, 255, 255));

            if (isRateUp && data.NextPityStatus is GachaNextPityStatus.FiftyFifty or GachaNextPityStatus.Guaranteed)
            {
                DrawNextPityIndicator(ds, data, sansFont, x, y + 45f, width);
            }
        }
        else
        {
            using var suffixLayout = CreateTextLayout(ds, "pity", sansFont, 36f, FontWeightNormal, 140, 48, CanvasHorizontalAlignment.Right);
            float rightEdge = x + width;
            ds.DrawTextLayout(suffixLayout, rightEdge - 140f, y + 45f, Color.FromArgb(153, 255, 255, 255));

            float numRight = rightEdge - (float)suffixLayout.LayoutBounds.Width - 16f;
            using var numLayout = CreateTextLayout(ds, pityNumber, displayFont, 80f, FontWeightNormal, 220, 104, CanvasHorizontalAlignment.Right);
            ds.DrawTextLayout(numLayout, numRight - 220f, y, Colors.White);
        }

        float barY = y + 124f;
        ds.FillRoundedRectangle(x, barY, width, 20, 10, 10, Color.FromArgb(64, 255, 255, 255));

        double ratio = data.MaxPity > 0 ? Math.Clamp((double)data.CurrentPity / data.MaxPity, 0d, 1d) : 0d;
        float fillW = Math.Max(ratio > 0 ? 20f : 0f, (float)(width * ratio));
        if (fillW > 0)
        {
            ds.FillRoundedRectangle(x, barY, fillW, 20, 10, 10, fillColor);
        }
    }

    private static void DrawNextPityIndicator(
        CanvasDrawingSession ds,
        GachaCardData data,
        string font,
        float x,
        float y,
        float width)
    {
        string odds = data.IsSeventyFiveTwentyFive ? "75/25" : "50/50";
        string text = $"{odds} • guaranteed";
        bool isGuaranteed = data.NextPityStatus == GachaNextPityStatus.Guaranteed;

        using var layout = CreateTextLayout(ds, text, font, 36f, FontWeightNormal, 420, 48, CanvasHorizontalAlignment.Right);
        layout.SetColor(0, odds.Length, isGuaranteed ? Color.FromArgb(115, 255, 255, 255) : Colors.White);
        layout.SetColor(odds.Length, 3, Color.FromArgb(153, 255, 255, 255));
        layout.SetColor(odds.Length + 3, "guaranteed".Length, isGuaranteed ? Colors.White : Color.FromArgb(115, 255, 255, 255));

        ds.DrawTextLayout(layout, x + width - 420f, y, Colors.White);
    }

    private static void DrawStatGrid(
        CanvasDrawingSession ds,
        GachaCardData data,
        float x,
        float y,
        float col2Offset,
        float row2Offset,
        float colWidth,
        string topLabel,
        string midLabel,
        bool rightAligned,
        int subMultiplier)
    {
        string headingFont = ResolveFont(data.CustomFontFamily, "Lato");
        string numberFont = ResolveFont(data.CustomFontFamily, "Dosis");
        CanvasHorizontalAlignment align = rightAligned ? CanvasHorizontalAlignment.Right : CanvasHorizontalAlignment.Left;

        string topPercent = $"{(data.TopRarityRatio * 100):F2}%";
        string midPercent = $"{(data.MidRarityRatio * 100):F2}%";
        string bannerSub = (data.BannerPulls * subMultiplier).ToString("N0", CultureInfo.InvariantCulture);
        string lifetimeSub = (data.LifetimePulls * subMultiplier).ToString("N0", CultureInfo.InvariantCulture);

        DrawStatCell(ds, topLabel, topPercent, null, headingFont, numberFont, x, y, colWidth, align);
        DrawStatCell(ds, "BANNER PULLS", data.BannerPulls.ToString(CultureInfo.InvariantCulture), bannerSub, headingFont, numberFont, x + col2Offset, y, colWidth, align);
        DrawStatCell(ds, midLabel, midPercent, null, headingFont, numberFont, x, y + row2Offset, colWidth, align);
        DrawStatCell(ds, "LIFETIME PULLS", data.LifetimePulls.ToString(CultureInfo.InvariantCulture), lifetimeSub, headingFont, numberFont, x + col2Offset, y + row2Offset, colWidth, align);
    }

    private static void DrawStatCell(
        CanvasDrawingSession ds,
        string label,
        string value,
        string? subValue,
        string headingFont,
        string numberFont,
        float x,
        float y,
        float width,
        CanvasHorizontalAlignment align)
    {
        using var labelLayout = CreateTextLayout(ds, label.ToUpperInvariant(), headingFont, 32f, FontWeightBold, width, 40, align);
        ds.DrawTextLayout(labelLayout, x, y, Colors.White);

        using var valLayout = CreateTextLayout(ds, value, numberFont, 96f, FontWeightExtraBold, width + 80f, 122, align);
        float valX = align == CanvasHorizontalAlignment.Right ? x - 80f : x;
        ds.DrawTextLayout(valLayout, valX, y + 38f, Colors.White); // was y + 36f

        if (!string.IsNullOrEmpty(subValue))
        {
            using var subLayout = CreateTextLayout(ds, subValue, headingFont, 24f, FontWeightBold, width, 30, align);
            ds.DrawTextLayout(subLayout, x, y + 154f, Color.FromArgb(178, 255, 255, 255)); // was y + 146f
        }
    }

    private static void DrawGenshinRecentPulls(
        CanvasDrawingSession ds,
        CanvasDevice device,
        GachaCardData data,
        LoadedCardAssets assets,
        float startX,
        float startY,
        bool useFourStarFrame)
    {
        CanvasBitmap? frame = useFourStarFrame ? assets.GenshinRarity4Bg : assets.GenshinRarity5Bg;
        string font = ResolveFont(data.CustomFontFamily, "Balsamiq Sans");

        for (int i = 0; i < Math.Min(5, data.RecentPulls.Count); i++)
        {
            var item = data.RecentPulls[i];
            float tileX = startX + i * 213f;
            var tileRect = new Rect(tileX, startY, 171, 207);

            using var tileClip = CreateSelectiveRoundedRect(device, tileRect, 14, 14, 30, 14);
            using (ds.CreateLayer(1f, tileClip))
            {
                if (frame is not null)
                {
                    ds.DrawImage(frame, tileRect, new Rect(0, 0, frame.Size.Width, frame.Size.Height));
                }
                else
                {
                    ds.FillRectangle(tileRect, Color.FromArgb(255, 224, 168, 86));
                }

                if (assets.RecentIcons.TryGetValue(item.ItemId, out var icon))
                {
                    DrawImageAspectFill(ds, icon, new Rect(tileX, startY, 171, 171));
                }
                else
                {
                    ds.FillRectangle(tileX, startY, 171, 171, Color.FromArgb(255, 217, 217, 217));
                }

                // Light footer strip for pity text
                ds.FillRectangle(tileX, startY + 168f, 171, 39, Color.FromArgb(238, 232, 226, 213));
                using var pityLayout = CreateTextLayout(
                    ds,
                    item.Pity.ToString(CultureInfo.InvariantCulture),
                    font,
                    28f, // was 34f
                    FontWeightBold,
                    171,
                    39, // match strip height
                    CanvasHorizontalAlignment.Center);
                ds.DrawTextLayout(pityLayout, tileX, startY + 170f, Colors.Black); // was startY + 166f
            }
        }
    }

    private static void DrawStarRailRecentPulls(
        CanvasDrawingSession ds,
        CanvasDevice device,
        GachaCardData data,
        LoadedCardAssets assets,
        float startX,
        float startY)
    {
        string font = ResolveFont(data.CustomFontFamily, "Balsamiq Sans");

        for (int i = 0; i < Math.Min(5, data.RecentPulls.Count); i++)
        {
            var item = data.RecentPulls[i];
            float tileX = startX + i * 213f;
            var tileRect = new Rect(tileX, startY, 171, 200);

            using var tileClip = CanvasGeometry.CreateRoundedRectangle(device, tileRect, 8, 8);
            using (ds.CreateLayer(1f, tileClip))
            {
                if (assets.HsrRarity5Bg is not null)
                {
                    ds.DrawImage(assets.HsrRarity5Bg, tileRect, new Rect(0, 0, assets.HsrRarity5Bg.Size.Width, assets.HsrRarity5Bg.Size.Height));
                }
                else
                {
                    ds.FillRectangle(tileRect, Color.FromArgb(255, 198, 155, 86));
                }

                if (assets.RecentIcons.TryGetValue(item.ItemId, out var icon))
                {
                    DrawImageAspectFit(ds, icon, new Rect(tileX, startY, 171, 162));
                }
                else
                {
                    ds.FillRectangle(tileX, startY, 171, 162, Color.FromArgb(255, 217, 217, 217));
                }

                ds.FillRectangle(tileX, startY + 162f, 171, 38, Color.FromArgb(220, 26, 26, 34));
                using var pityLayout = CreateTextLayout(ds, item.Pity.ToString(CultureInfo.InvariantCulture), font, 34f, FontWeightBold, 171, 40, CanvasHorizontalAlignment.Center);
                ds.DrawTextLayout(pityLayout, tileX, startY + 160f, Colors.White);
            }
        }
    }

    private static void DrawZzzRecentPulls(
    CanvasDrawingSession ds,
    CanvasDevice device,
    GachaCardData data,
    LoadedCardAssets assets,
    float startX,
    float startY)
    {
        string font = ResolveFont(data.CustomFontFamily, "Balsamiq Sans");

        for (int i = 0; i < Math.Min(4, data.RecentPulls.Count); i++)
        {
            var item = data.RecentPulls[i];
            float tileX = startX + i * 281f;
            var tileRect = new Rect(tileX, startY, 256, 250);

            if (assets.RecentIcons.TryGetValue(item.ItemId, out var icon))
            {
                using var tileClip = CanvasGeometry.CreateRoundedRectangle(device, tileRect, 20, 20);
                using (ds.CreateLayer(1f, tileClip))
                {
                    DrawImageAspectFill(ds, icon, tileRect);
                }
            }

            using var pityLayout = CreateTextLayout(
                ds,
                item.Pity.ToString(CultureInfo.InvariantCulture),
                font,
                34f,
                FontWeightBold,
                256,
                44,
                CanvasHorizontalAlignment.Center);
            ds.DrawTextLayout(pityLayout, tileX, startY + 258f, Colors.White);
        }
    }

    private static void DrawFeaturedBottomBlock(
        CanvasDrawingSession ds,
        CanvasDevice device,
        GachaCardData data,
        GachaCardPullItem featured,
        float x,
        float topY,
        float maxWidth,
        Color accentColor,
        Color starColor,
        bool showPill,
        bool rightAligned)
    {
        string dosis = ResolveFont(data.CustomFontFamily, "Dosis");
        string starFont = ResolveFont(data.CustomFontFamily, "Momo Trust Display");
        string pillFont = ResolveFont(data.CustomFontFamily, "Lato");
        CanvasHorizontalAlignment align = rightAligned ? CanvasHorizontalAlignment.Right : CanvasHorizontalAlignment.Left;

        string latestLabel = $"LATEST {featured.DisplayStars} ★";
        string dateText = featured.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string starsText = string.Join(" ", System.Linq.Enumerable.Repeat("★", Math.Clamp(featured.DisplayStars, 1, 5)));
        string itemName = string.IsNullOrWhiteSpace(featured.Name) ? "—" : featured.Name;

        if (!rightAligned)
        {
            using var latestLayout = CreateTextLayout(ds, latestLabel, dosis, 44f, FontWeightExtraBold, maxWidth, 56);
            ds.DrawTextLayout(latestLayout, x, topY, accentColor);

            DrawAutoFitText(ds, itemName, dosis, 128f, FontWeightBold, new Rect(x, topY + 46f, maxWidth, 162), Colors.White, CanvasHorizontalAlignment.Left);

            using var starsLayout = CreateTextLayout(ds, starsText, starFont, 56f, FontWeightNormal, maxWidth, 74);
            ds.DrawTextLayout(starsLayout, x, topY + 196f, starColor); // was + 190f

            string pityNum = featured.Pity.ToString(CultureInfo.InvariantCulture);
            using var pityLayout = CreateTextLayout(ds, pityNum, dosis, 100f, FontWeightExtraBold, 240, 126);
            ds.DrawTextLayout(pityLayout, x, topY + 258f, accentColor);

            float cursorX = x + (float)pityLayout.LayoutBounds.Width + 18f;
            using var pullsLayout = CreateTextLayout(ds, "pulls", dosis, 48f, FontWeightNormal, 140, 62);
            ds.DrawTextLayout(pullsLayout, cursorX, topY + 300f, accentColor);
            cursorX += (float)pullsLayout.LayoutBounds.Width + 24f;

            if (showPill && TryGetOutcomeLabel(featured.Outcome, out string pillLabel))
            {
                DrawRoundedStatusPill(ds, pillLabel, pillFont, cursorX, topY + 305f);
                cursorX += 206f;
            }

            using var dateLayout = CreateTextLayout(ds, dateText, dosis, 24f, FontWeightMedium, 200, 32);
            ds.DrawTextLayout(dateLayout, cursorX, topY + 314f, Color.FromArgb(204, 255, 255, 255));
        }
        else
        {
            float rightEdge = x + maxWidth;

            using var latestLayout = CreateTextLayout(ds, latestLabel, dosis, 44f, FontWeightExtraBold, 340, 56, CanvasHorizontalAlignment.Right);
            ds.DrawTextLayout(latestLayout, rightEdge - 340f, topY, accentColor);

            float dateRight = rightEdge - (float)latestLayout.LayoutBounds.Width - 20f;
            using var dateLayout = CreateTextLayout(ds, dateText, dosis, 24f, FontWeightMedium, 200, 32, CanvasHorizontalAlignment.Right);
            ds.DrawTextLayout(dateLayout, dateRight - 200f, topY + 18f, Color.FromArgb(204, 255, 255, 255));

            DrawAutoFitText(ds, itemName, dosis, 128f, FontWeightBold, new Rect(x, topY + 42f, maxWidth, 162), Colors.White, align);

            using var starsLayout = CreateTextLayout(ds, starsText, starFont, 56f, FontWeightNormal, maxWidth, 74, align);
            ds.DrawTextLayout(starsLayout, x, topY + 190f, starColor);

            using var pullsLayout = CreateTextLayout(ds, "pulls", dosis, 48f, FontWeightNormal, 140, 62, CanvasHorizontalAlignment.Right);
            ds.DrawTextLayout(pullsLayout, rightEdge - 140f, topY + 300f, accentColor);

            float pityRight = rightEdge - (float)pullsLayout.LayoutBounds.Width - 16f;
            string pityNum = featured.Pity.ToString(CultureInfo.InvariantCulture);
            using var pityLayout = CreateTextLayout(ds, pityNum, dosis, 100f, FontWeightExtraBold, 240, 126, CanvasHorizontalAlignment.Right);
            ds.DrawTextLayout(pityLayout, pityRight - 240f, topY + 252f, accentColor);

            if (showPill && TryGetOutcomeLabel(featured.Outcome, out string pillLabel))
            {
                float pillX = pityRight - (float)pityLayout.LayoutBounds.Width - 216f;
                DrawRoundedStatusPill(ds, pillLabel, pillFont, pillX, topY + 305f);
            }
        }
    }

    private static void DrawZzzBannerPill(
        CanvasDrawingSession ds,
        string bannerName,
        string? customFont,
        float x,
        float y,
        float width,
        float height)
    {
        ds.FillRoundedRectangle(x, y, width, height, 24, 24, Color.FromArgb(23, 255, 255, 255));
        ds.DrawRoundedRectangle(x, y, width, height, 24, 24, Color.FromArgb(255, 34, 34, 34), 2f);

        DrawAutoFitText(
            ds,
            bannerName,
            ResolveFont(customFont, "Lato"),
            28f,
            FontWeightNormal,
            new Rect(x + 14, y + 6, width - 28, height - 12),
            Colors.White,
            CanvasHorizontalAlignment.Center);
    }

    private static void DrawRoundedStatusPill(CanvasDrawingSession ds, string label, string font, float x, float y)
    {
        ds.FillRoundedRectangle(x, y, 188, 45, 22.5f, 22.5f, Colors.White);
        using var format = new CanvasTextFormat
        {
            FontFamily = font,
            FontSize = 30f,
            FontWeight = FontWeightBold,
            FontStyle = Windows.UI.Text.FontStyle.Italic,
            HorizontalAlignment = CanvasHorizontalAlignment.Center,
            VerticalAlignment = CanvasVerticalAlignment.Center,
        };
        ds.DrawText(label, new Rect(x, y - 2, 188, 45), Colors.Black, format);
    }

    private static void DrawTiltedStatusPill(CanvasDrawingSession ds, string label, string font, float x, float y, float degrees)
    {
        var previousTransform = ds.Transform;
        Vector2 pivot = new(x + 112.5f, y + 30f);
        ds.Transform = Matrix3x2.CreateRotation(degrees * MathF.PI / 180f, pivot) * previousTransform;

        ds.FillRoundedRectangle(x, y, 225, 60, 14, 14, Colors.White);
        using var format = new CanvasTextFormat
        {
            FontFamily = font,
            FontSize = 36f,
            FontWeight = FontWeightBold,
            HorizontalAlignment = CanvasHorizontalAlignment.Center,
            VerticalAlignment = CanvasVerticalAlignment.Center,
        };
        ds.DrawText(label, new Rect(x, y, 225, 60), Colors.Black, format);
        ds.Transform = previousTransform;
    }

    private static void DrawSoftShadow(CanvasDrawingSession ds, CanvasDevice device, Rect bounds)
    {
        Vector2 center = new((float)(bounds.X + bounds.Width / 2), (float)(bounds.Y + bounds.Height / 2));
        using var brush = new CanvasRadialGradientBrush(device, Color.FromArgb(210, 0, 0, 0), Color.FromArgb(0, 0, 0, 0))
        {
            Center = center,
            RadiusX = (float)bounds.Width / 2f,
            RadiusY = (float)bounds.Height / 2f,
        };
        ds.FillEllipse(center, (float)bounds.Width / 2f, (float)bounds.Height / 2f, brush);
    }

    private static void DrawBlurredBlob(CanvasDrawingSession ds, Rect bounds, Color color, float blurAmount)
    {
        using var cmd = new CanvasCommandList(ds);
        using (var cds = cmd.CreateDrawingSession())
        {
            cds.FillRectangle(bounds, color);
        }
        using var blur = new GaussianBlurEffect
        {
            Source = cmd,
            BlurAmount = blurAmount,
            BorderMode = EffectBorderMode.Soft,
        };
        ds.DrawImage(blur);
    }

    private static void DrawWatermarkLogo(CanvasDrawingSession ds, CanvasBitmap? logo, float x, float y)
    {
        if (logo is null)
        {
            return;
        }

        ds.DrawImage(logo, new Rect(x, y, 89, 89), new Rect(0, 0, logo.Size.Width, logo.Size.Height), 0.45f, CanvasImageInterpolation.HighQualityCubic);
    }

    #endregion

    #region Asset Loading & Geometry Helpers

    private async Task<LoadedCardAssets> LoadAssetsAsync(CanvasDevice device, GachaCardData data, CancellationToken cancellationToken)
    {
        var assets = new LoadedCardAssets();

        assets.Logo = await TryLoadLocalBitmapAsync(device, Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png"), cancellationToken).ConfigureAwait(false);
        assets.GenshinRarity5Bg = await TryLoadLocalBitmapAsync(device, Path.Combine(AppContext.BaseDirectory, "Assets", "Gacha", "hk4e", "Rarity_5_Background.png"), cancellationToken).ConfigureAwait(false);
        assets.GenshinRarity4Bg = await TryLoadLocalBitmapAsync(device, Path.Combine(AppContext.BaseDirectory, "Assets", "Gacha", "hk4e", "Rarity_4_Background.png"), cancellationToken).ConfigureAwait(false);
        assets.HsrRarity5Bg = await TryLoadLocalBitmapAsync(device, Path.Combine(AppContext.BaseDirectory, "Assets", "Gacha", "hkrpg", "FrameIconRarity05.png"), cancellationToken).ConfigureAwait(false);
        assets.ZzzRankIcon = await TryLoadLocalBitmapAsync(device, Path.Combine(AppContext.BaseDirectory, "Assets", "Gacha", "nap", "S_Level_S.png"), cancellationToken).ConfigureAwait(false);

        if (data.ShowProfilePicture && !string.IsNullOrWhiteSpace(data.ProfileAvatarLocalPath))
        {
            assets.ProfileAvatar = await TryLoadLocalBitmapAsync(device, data.ProfileAvatarLocalPath, cancellationToken).ConfigureAwait(false);
        }

        if (data.FeaturedPull is not null && !string.IsNullOrWhiteSpace(data.FeaturedPull.SplashImageLocalPath))
        {
            assets.FeaturedSplash = await TryLoadLocalBitmapAsync(device, data.FeaturedPull.SplashImageLocalPath, cancellationToken).ConfigureAwait(false);
        }

        foreach (var pull in data.RecentPulls)
        {
            if (assets.RecentIcons.ContainsKey(pull.ItemId) || string.IsNullOrWhiteSpace(pull.SmallIconLocalPath))
            {
                continue;
            }

            var bmp = await TryLoadLocalBitmapAsync(device, pull.SmallIconLocalPath, cancellationToken).ConfigureAwait(false);
            if (bmp is not null)
            {
                assets.RecentIcons[pull.ItemId] = bmp;
            }
        }

        return assets;
    }

    private async Task<CanvasBitmap?> TryLoadLocalBitmapAsync(CanvasDevice device, string? path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var fs = File.OpenRead(path);
            return await CanvasBitmap.LoadAsync(device, fs.AsRandomAccessStream()).AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed loading GachaCard asset {Path}", path);
            return null;
        }
    }

    private static void DrawImageAspectFit(CanvasDrawingSession ds, CanvasBitmap image, Rect dest)
    {
        double srcW = image.Size.Width;
        double srcH = image.Size.Height;
        double scale = Math.Min(dest.Width / srcW, dest.Height / srcH);
        double w = srcW * scale;
        double h = srcH * scale;
        double x = dest.X + (dest.Width - w) / 2.0;
        double y = dest.Y + (dest.Height - h) / 2.0;
        ds.DrawImage(image, new Rect(x, y, w, h), new Rect(0, 0, srcW, srcH), 1f, CanvasImageInterpolation.HighQualityCubic);
    }

    private static void DrawImageAspectFill(CanvasDrawingSession ds, CanvasBitmap image, Rect dest)
    {
        double srcW = image.Size.Width;
        double srcH = image.Size.Height;
        double targetAspect = dest.Width / dest.Height;
        double srcAspect = srcW / srcH;

        Rect srcRect;
        if (srcAspect > targetAspect)
        {
            double cropW = srcH * targetAspect;
            srcRect = new Rect((srcW - cropW) / 2.0, 0, cropW, srcH);
        }
        else
        {
            double cropH = srcW / targetAspect;
            srcRect = new Rect(0, (srcH - cropH) / 2.0, srcW, cropH);
        }

        ds.DrawImage(image, dest, srcRect, 1f, CanvasImageInterpolation.HighQualityCubic);
    }

    private static CanvasGeometry CreateSelectiveRoundedRect(
        CanvasDevice device,
        Rect rect,
        float tl,
        float tr,
        float br,
        float bl)
    {
        float x = (float)rect.X;
        float y = (float)rect.Y;
        float w = (float)rect.Width;
        float h = (float)rect.Height;

        using var builder = new CanvasPathBuilder(device);
        builder.BeginFigure(x + tl, y);
        builder.AddLine(x + w - tr, y);
        if (tr > 0) builder.AddArc(new Vector2(x + w, y + tr), tr, tr, 0, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
        builder.AddLine(x + w, y + h - br);
        if (br > 0) builder.AddArc(new Vector2(x + w - br, y + h), br, br, 0, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
        builder.AddLine(x + bl, y + h);
        if (bl > 0) builder.AddArc(new Vector2(x, y + h - bl), bl, bl, 0, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
        builder.AddLine(x, y + tl);
        if (tl > 0) builder.AddArc(new Vector2(x + tl, y), tl, tl, 0, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
        builder.EndFigure(CanvasFigureLoop.Closed);
        return CanvasGeometry.CreatePath(builder);
    }

    private static (Color C1, Color C2, Color C3) ResolvePaletteColors(GachaCardData data)
    {
        if (data.UseSystemColor)
        {
            try
            {
                Color accent = new UISettings().GetColorValue(UIColorType.Accent);
                return (
                    BlendWithBlack(accent, 0.55f),
                    BlendWithBlack(accent, 0.78f),
                    BlendWithBlack(accent, 0.25f));
            }
            catch
            {
            }
        }

        return (
            ParseHexColor(data.BackgroundColor1, Color.FromArgb(255, 15, 20, 100)),
            ParseHexColor(data.BackgroundColor2, Color.FromArgb(255, 21, 26, 56)),
            ParseHexColor(data.BackgroundColor3, Color.FromArgb(255, 86, 110, 206)));
    }

    private static Color BlendWithBlack(Color c, float darkenFactor)
    {
        float keep = Math.Clamp(1f - darkenFactor, 0f, 1f);
        return Color.FromArgb(255, (byte)(c.R * keep), (byte)(c.G * keep), (byte)(c.B * keep));
    }

    public static Color ParseHexColor(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback;
        }

        string span = hex.Trim().TrimStart('#');
        if (span.Length == 6 &&
            byte.TryParse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) &&
            byte.TryParse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) &&
            byte.TryParse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            return Color.FromArgb(255, r, g, b);
        }

        if (span.Length == 8 &&
            byte.TryParse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte a) &&
            byte.TryParse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r) &&
            byte.TryParse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g) &&
            byte.TryParse(span[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b))
        {
            return Color.FromArgb(a, r, g, b);
        }

        return fallback;
    }

    private static bool TryGetOutcomeLabel(GachaPullOutcome outcome, out string label)
    {
        label = outcome switch
        {
            GachaPullOutcome.Guaranteed => "guaranteed",
            GachaPullOutcome.FiftyFiftyWon => "won 50/50",
            GachaPullOutcome.FiftyFiftyLost => "lost 50/50",
            _ => string.Empty,
        };
        return !string.IsNullOrEmpty(label);
    }

    private static string ResolveFont(string? customFontFamily, string defaultFont)
        => !string.IsNullOrWhiteSpace(customFontFamily) ? customFontFamily.Trim() : defaultFont;

    private static CanvasTextLayout CreateTextLayout(
        ICanvasResourceCreator resourceCreator,
        string text,
        string fontFamily,
        float fontSize,
        Windows.UI.Text.FontWeight fontWeight,
        float maxWidth,
        float maxHeight,
        CanvasHorizontalAlignment alignment = CanvasHorizontalAlignment.Left)
    {
        using var format = new CanvasTextFormat
        {
            FontFamily = fontFamily,
            FontSize = fontSize,
            FontWeight = fontWeight,
            HorizontalAlignment = alignment,
            WordWrapping = CanvasWordWrapping.NoWrap,
            TrimmingGranularity = CanvasTextTrimmingGranularity.Character,
            TrimmingSign = CanvasTrimmingSign.Ellipsis,
        };
        return new CanvasTextLayout(resourceCreator, text, format, maxWidth, maxHeight);
    }

    private static void DrawAutoFitText(
        CanvasDrawingSession ds,
        string text,
        string fontFamily,
        float initialSize,
        Windows.UI.Text.FontWeight fontWeight,
        Rect bounds,
        Color color,
        CanvasHorizontalAlignment alignment)
    {
        float size = initialSize;
        while (size > 36f)
        {
            using var testLayout = CreateTextLayout(ds, text, fontFamily, size, fontWeight, (float)bounds.Width * 2f, (float)bounds.Height, alignment);
            if (testLayout.LayoutBounds.Width <= bounds.Width)
            {
                break;
            }
            size -= 6f;
        }

        using var finalLayout = CreateTextLayout(ds, text, fontFamily, size, fontWeight, (float)bounds.Width, (float)bounds.Height, alignment);
        float drawY = (float)(bounds.Y + (bounds.Height - finalLayout.LayoutBounds.Height) / 2.0 - finalLayout.LayoutBounds.Top);
        ds.DrawTextLayout(finalLayout, (float)bounds.X, drawY, color);
    }

    private static readonly Windows.UI.Text.FontWeight FontWeightNormal = new(400);
    private static readonly Windows.UI.Text.FontWeight FontWeightMedium = new(500);
    private static readonly Windows.UI.Text.FontWeight FontWeightBold = new(700);
    private static readonly Windows.UI.Text.FontWeight FontWeightExtraBold = new(800);

    private sealed class LoadedCardAssets : IDisposable
    {
        public CanvasBitmap? Logo { get; set; }
        public CanvasBitmap? GenshinRarity5Bg { get; set; }
        public CanvasBitmap? GenshinRarity4Bg { get; set; }
        public CanvasBitmap? HsrRarity5Bg { get; set; }
        public CanvasBitmap? ZzzRankIcon { get; set; }
        public CanvasBitmap? ProfileAvatar { get; set; }
        public CanvasBitmap? FeaturedSplash { get; set; }
        public Dictionary<int, CanvasBitmap> RecentIcons { get; } = [];

        public void Dispose()
        {
            Logo?.Dispose();
            GenshinRarity5Bg?.Dispose();
            GenshinRarity4Bg?.Dispose();
            HsrRarity5Bg?.Dispose();
            ZzzRankIcon?.Dispose();
            ProfileAvatar?.Dispose();
            FeaturedSplash?.Dispose();
            foreach (var bmp in RecentIcons.Values)
            {
                bmp.Dispose();
            }
            RecentIcons.Clear();
        }
    }

    #endregion
}
