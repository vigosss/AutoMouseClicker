using System.Runtime.InteropServices;
using Emgu.CV.Structure;
using Ming_AutoClicker.Models;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Ming_AutoClicker.Services;

/// <summary>Owns the optional shared screenshot for one sequential macro run.
/// Input authorization always consults the live frame sources.</summary>
internal sealed class MacroVision(ImageMatchService images, ColorSearchService colors) : IDisposable
{
    private LockedFrame? _locked;
    private OcrEngine? _engine;
    public bool IsLocked => _locked != null;

    public void Lock()
    {
        Unlock();
        _locked = new LockedFrame(images.FrameSource);
    }

    public void Unlock()
    {
        _locked?.Dispose();
        _locked = null;
    }

    public void Dispose() => Unlock();

    public Task<MatchResult> SearchAsync(FindImageAction action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = images.MatchCaptured(action, _locked ?? images.FrameSource, token);
        token.ThrowIfCancellationRequested();
        return Task.FromResult(result);
    }

    public async Task<MatchResult> SearchVerifiedAsync(FindImageAction action, CancellationToken token)
    {
        var previous = await SearchAsync(action, token).ConfigureAwait(false);
        return previous.Found ? VerifyTarget(action, previous, token) : previous;
    }

    public Task<bool> VerifyAsync(FindImageAction action, MatchResult previous, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!previous.Found || action.Operation == "SaveAll" && previous.Candidates.Count != 1)
            return Task.FromResult(false);
        return Task.FromResult(VerifyTarget(action, previous, token).Found);
    }

    private MatchResult VerifyTarget(FindImageAction action, MatchResult previous, CancellationToken token)
    {
        // A second target may have appeared after the result was stored. Recheck the
        // whole scope before the final narrow verification immediately before input.
        var fresh = images.FindImage(action, token);
        token.ThrowIfCancellationRequested();
        if (!fresh.Found && !fresh.IsOrdinaryMiss) return fresh;
        if (!fresh.Found || action.Operation == "SaveAll" && fresh.Candidates.Count != 1 ||
            !SamePosition(previous, fresh)) return Changed(fresh);

        var verified = images.VerifyFreshFrame(action, fresh, token, 300);
        token.ThrowIfCancellationRequested();
        return verified.Found && !SamePosition(previous, verified) ? Changed(verified) : verified;
    }

    private static bool SamePosition(MatchResult previous, MatchResult current) =>
        previous.CaptureBounds == current.CaptureBounds && previous.TemplateIndex == current.TemplateIndex &&
        previous.TemplatePath == current.TemplatePath && previous.ClickX == current.ClickX && previous.ClickY == current.ClickY;

    private static MatchResult Changed(MatchResult result)
    {
        result.Found = false;
        result.FailureReason = MatchFailureReason.TargetChanged;
        result.ErrorMessage = LocalizationService.Current.GetString("MatchTargetChanged");
        return result;
    }

    public Task<MatchResult> SearchColorAsync(FindColorAction action, CancellationToken token, bool verifyBeforeReturn = true)
    {
        token.ThrowIfCancellationRequested();
        var source = _locked == null ? colors : new ColorSearchService(_locked);
        var result = source.FindColor(action, token);
        if (result.Found && verifyBeforeReturn)
            result = ColorSearchService.CheckSamePosition(result, colors.FindColor(action, token));
        token.ThrowIfCancellationRequested();
        return Task.FromResult(result);
    }

    /// <summary>Windows OCR uses installed language packs. No screenshot is written to disk or uploaded.</summary>
    public async Task<string> ReadTextAsync(FlowAction ocr, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ocr.Kind != FlowKind.Ocr || !MacroActionValidator.TryValidate(ocr, out _))
            throw new ArgumentException(LocalizationService.Current.GetString("ColorInvalidRegion"));
        var region = new ImageSearchScope
        {
            Kind = ImageSearchScopeKind.Region, X = ocr.X, Y = ocr.Y,
            Width = ocr.EndX - ocr.X, Height = ocr.EndY - ocr.Y
        };
        if (region.Width > OcrEngine.MaxImageDimension || region.Height > OcrEngine.MaxImageDimension)
            throw new InvalidOperationException(LocalizationService.Current.Format("NodeOcrSize", OcrEngine.MaxImageDimension));

        _engine ??= OcrEngine.TryCreateFromUserProfileLanguages()
            ?? throw new InvalidOperationException(LocalizationService.Current.GetString("NodeOcrUnavailable"));
        using var bitmap = ReadBitmap(region, token);
        token.ThrowIfCancellationRequested();
        var result = await _engine.RecognizeAsync(bitmap).AsTask(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return result.Text;
    }

    private SoftwareBitmap ReadBitmap(ImageSearchScope region, CancellationToken token)
    {
        using var frame = (_locked ?? images.FrameSource).Capture(region);
        token.ThrowIfCancellationRequested();
        using var bgra = frame.Image.Convert<Bgra, byte>();
        using var writer = new DataWriter();
        var bytes = MemoryMarshal.CreateReadOnlySpan(ref bgra.Data[0, 0, 0], checked(bgra.Width * bgra.Height * 4));
        writer.WriteBytes(bytes.ToArray());
        return SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Bgra8,
            bgra.Width, bgra.Height, BitmapAlphaMode.Ignore);
    }

    private sealed class LockedFrame : IImageFrameSource, IDisposable
    {
        private readonly CapturedImageFrame _desktop;
        private readonly IReadOnlyList<ImageWindowInfo> _windows;

        public LockedFrame(IImageFrameSource source)
        {
            _windows = source is DesktopImageFrameSource ? ImageSearchScopeService.GetWindows() : [];
            _desktop = source.Capture(new ImageSearchScope());
        }

        public CapturedImageFrame Capture(ImageSearchScope scope)
        {
            if (scope.Kind == ImageSearchScopeKind.Desktop) return _desktop.View(_desktop.Bounds, _desktop.Dpi);
            if (scope.Kind == ImageSearchScopeKind.Region)
            {
                var region = scope.GetRectangle();
                if (!ImageSearchScopeService.IsCoveredByScreens(region, _desktop.VisibleRegions))
                    throw new ImageSearchScopeException("ImageScopeOutsideScreen");
                return _desktop.View(region, _desktop.Dpi);
            }

            var resolved = ImageSearchScopeService.Resolve(scope);
            var previous = _windows.FirstOrDefault(window => window.Handle == resolved.WindowHandle);
            if (previous == null || previous.Title != scope.WindowTitle || previous.ClassName != scope.WindowClassName ||
                !string.Equals(previous.ProcessName, scope.WindowProcessName, StringComparison.OrdinalIgnoreCase) ||
                ImageSearchScopeService.ToScreenRegion(previous.Bounds, scope.WindowRegion) != resolved.Bounds)
                throw new ImageSearchScopeException("ImageScopeMoved");
            ImageSearchScopeService.EnsureWindowUnobscured(resolved.WindowHandle, resolved.Bounds);
            return _desktop.View(resolved.Bounds, resolved.Dpi);
        }

        public void Dispose() => _desktop.Dispose();
    }
}
