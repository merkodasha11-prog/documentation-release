using System.Text.Json.Serialization;

namespace ReleaseBuilder.Core;

public enum BlockKind { Word, Graphics, Vr, Svr, Pdf }
public sealed record StampPosition(double CenterX,double CenterY);

public sealed class ReleaseBlock
{
    public bool Included { get; set; } = true;
    public BlockKind Kind { get; set; }
    public string Source { get; set; } = "";
    public string Name { get; set; } = "";
    [JsonIgnore] public string KindLabel => Kind switch { BlockKind.Word => "Word", BlockKind.Graphics => "Графика", BlockKind.Vr => "ВР", BlockKind.Svr => "СВР", _ => "PDF" };
}

public sealed class ReleaseOptions
{
    public const double DefaultNumberHeightMm = 3.5;
    public static bool IsValidNumberHeight(double value) => double.IsFinite(value) && value > 0 && value <= 50;
    public SourceFolders SourceFolders { get; set; } = new();
    public string Code { get; set; } = "";
    public string? LastDetectedCode { get; set; }
    public bool? ManualCode { get; set; }
    public bool SourceTrackingInitialized { get; set; }
    public List<TrackedSource> SourceInventory { get; set; } = [];
    public Dictionary<string, string[]> KnownSourceFolders { get; set; } = [];
    public List<SourceChange> PendingSourceChanges { get; set; } = [];
    public string ExpertWorkbook { get; set; } = "";
    public string SummaryWorkbook { get; set; } = "";
    public string EstimatorWorkbook { get; set; } = "";
    public string SheetSet { get; set; } = "";
    public string ReadyGraphicsPdf { get; set; } = "";
    public string PreferredCadFormat { get; set; } = "DXF";
    public string PdfDevice { get; set; } = "DWG To PDF.pc3";
    public string PlotStyle { get; set; } = "monochrome.ctb";
    public string MediaOverride { get; set; } = "";
    public bool FallbackMissingPlotStyles { get; set; }
    public string OptionalMissingImages { get; set; } = "";
    public bool ForceGraphics { get; set; }
    public bool AcceptReadyGraphics { get; set; }
    public bool ReadyGraphicsAlreadyFormatted { get; set; }
    public bool ShowAutoCad { get; set; }
    public bool NumberPages { get; set; } = true;
    public double NumberHeightMm { get; set; } = DefaultNumberHeightMm;
    // null follows the documentation stage; explicit choices persist per project.
    public bool? NumberVrPages { get; set; }
    public bool? NumberSvrPages { get; set; }
    public bool ShouldNumber(BlockKind kind, Stage? stage) => NumberPages && kind switch
    {
        BlockKind.Graphics => true,
        BlockKind.Vr => NumberVrPages ?? stage == Stage.Rd,
        BlockKind.Svr => NumberSvrPages ?? stage == Stage.Rd,
        _ => false
    };
    public int FirstGraphicsNumber { get; set; }
    public double NumberRightMm { get; set; } = 3;
    public double NumberTopMm { get; set; } = 3;
    public double StampRightMm { get; set; } = 7;
    public double StampBottomMm { get; set; } = 22;
    public string StampText { get; set; } = SignalStampText.Default;
    public SignalStampColor StampFrameColor { get; set; } = SignalStampColor.Red;
    public SignalStampColor StampTextColor { get; set; } = SignalStampColor.Red;
    public double VersionOffsetMm { get; set; } = 5;
    public double VersionTopMm { get; set; }
    public Dictionary<string,StampPosition> StampPositions { get; set; } = [];
    public List<ReleaseBlock> Blocks { get; set; } = [];
}
