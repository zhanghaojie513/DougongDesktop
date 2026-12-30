using AwA.Arc;
using AwAUI.Icons.Lucide;
using AwAUI.Svg;

namespace DougongDesktop.AwAFrontend;

// Static references keep both Lucide catalogs trim-safe for the native desktop.
internal static class DesktopIcons
{
    public const string HintSize = "14px";
    public const string ActionSize = "16px";
    public const string NavigationSize = "18px";

    public static readonly SvgDocument Symbol = LoadSymbol();
    private static SvgDocument LoadSymbol()
    {
        using var reader = new StreamReader(typeof(DesktopIcons).Assembly.GetManifestResourceStream("Dougong.symbol.svg")!);
        return SvgDocument.Parse(reader.ReadToEnd().Replace("#000000", "currentColor"));
    }

    public static SvgDocument Archive => LucideIcons.Archive;
    public static SvgDocument ArrowDown => LucideIcons.ArrowDown;
    public static SvgDocument Brain => ArcIcons.Brain;
    public static SvgDocument ChevronDown => LucideIcons.ChevronDown;
    public static SvgDocument CirclePlus => LucideIcons.CirclePlus;
    public static SvgDocument Copy => LucideIcons.Copy;
    public static SvgDocument Cpu => LucideIcons.Cpu;
    public static SvgDocument Folder => LucideIcons.Folder;
    public static SvgDocument FolderPlus => LucideIcons.FolderPlus;
    public static SvgDocument GitBranch => ArcIcons.GitBranch;
    public static SvgDocument List => LucideIcons.List;
    public static SvgDocument MessageSquare => LucideIcons.MessageSquare;
    public static SvgDocument Package => LucideIcons.Package;
    public static SvgDocument PanelLeft => LucideIcons.PanelLeft;
    public static SvgDocument PanelRight => LucideIcons.PanelRight;
    public static SvgDocument Paperclip => LucideIcons.Paperclip;
    public static SvgDocument Pencil => LucideIcons.Pencil;
    public static SvgDocument Search => LucideIcons.Search;
    public static SvgDocument Settings => LucideIcons.Settings;
    public static SvgDocument ShieldCheck => LucideIcons.ShieldCheck;
    public static SvgDocument Shrink => ArcIcons.Shrink;
    public static SvgDocument Sparkles => LucideIcons.Sparkles;
    public static SvgDocument Square => LucideIcons.Square;
    public static SvgDocument SquarePen => LucideIcons.SquarePen;
    public static SvgDocument Flag => LucideIcons.Flag;
    public static SvgDocument ThumbsDown => LucideIcons.ThumbsDown;
    public static SvgDocument ThumbsUp => LucideIcons.ThumbsUp;
    public static SvgDocument User => LucideIcons.User;
    public static SvgDocument Users => LucideIcons.Users;
    public static SvgDocument Volume2 => LucideIcons.Volume2;
    public static SvgDocument X => LucideIcons.X;
    public static SvgDocument ArrowLeft => LucideIcons.ArrowLeft;
    public static SvgDocument ArrowUp => LucideIcons.ArrowUp;
    public static SvgDocument RefreshCw => LucideIcons.RefreshCw;
    public static SvgDocument Code => LucideIcons.Code;
    public static SvgDocument FolderOpen => LucideIcons.FolderOpen;
    public static SvgDocument Terminal => LucideIcons.Terminal;
    public static SvgDocument ExternalLink => LucideIcons.ExternalLink;
    public static SvgDocument Save => LucideIcons.Save;
    public static SvgDocument FileText => LucideIcons.FileText;
    public static SvgDocument FileCode => LucideIcons.FileCode;
    public static SvgDocument File => LucideIcons.File;
    public static SvgDocument Layers => LucideIcons.Layers;
    public static SvgDocument Maximize2 => LucideIcons.Maximize2;
    public static SvgDocument Minimize2 => LucideIcons.Minimize2;
    public static SvgDocument TriangleAlert => LucideIcons.TriangleAlert;
    public static SvgDocument Activity => LucideIcons.Activity;
    public static SvgDocument Bell => LucideIcons.Bell;
    public static SvgDocument Calendar => LucideIcons.Calendar;
    public static SvgDocument ChartLine => LucideIcons.ChartLine;
    public static SvgDocument Database => LucideIcons.Database;
    public static SvgDocument Gauge => LucideIcons.Gauge;
    public static SvgDocument Globe => LucideIcons.Globe;
    public static SvgDocument HardDrive => LucideIcons.HardDrive;
    public static SvgDocument Key => LucideIcons.Key;
    public static SvgDocument Palette => LucideIcons.Palette;
    public static SvgDocument Server => LucideIcons.Server;
    public static SvgDocument SlidersHorizontal => LucideIcons.SlidersHorizontal;
    public static SvgDocument ChevronRight => LucideIcons.ChevronRight;
}
