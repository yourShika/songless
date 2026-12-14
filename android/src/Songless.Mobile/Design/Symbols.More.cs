namespace Songless.Mobile.Design;

public static partial class Symbols
{
    // Phosphor icons the generated table doesn't have (MIT, see android/THIRD-PARTY-NOTICES.txt).
    static Symbols()
    {
        Data["video"] = "M249.45,69.31a12,12,0,0,0-12.51,1L212,88.43V72a20,20,0,0,0-20-20H32A20,20,0,0,0,12,72V184a20,20,0,0,0,20,20H192a20,20,0,0,0,20-20V167.57l24.94,18.14A12,12,0,0,0,256,176V80A12,12,0,0,0,249.45,69.31ZM188,180H36V76H188Zm44-27.57-20-14.54V118.11l20-14.54Z";
        Data["1.circle.fill"] = "M128,24A104,104,0,1,0,232,128,104.11,104.11,0,0,0,128,24Zm12,152a8,8,0,0,1-16,0V98.94l-11.56,7.71a8,8,0,1,1-8.88-13.31l24-16A8,8,0,0,1,140,84Z";
        Data["square.and.arrow.up.on.square"] = "M216.49,79.52l-56-56A12,12,0,0,0,152,20H56A20,20,0,0,0,36,40V216a20,20,0,0,0,20,20H200a20,20,0,0,0,20-20V88A12,12,0,0,0,216.49,79.52ZM183,80H160V57ZM60,212V44h76V92a12,12,0,0,0,12,12h48V212Zm100.49-72.49a12,12,0,0,1-17,17L140,153v31a12,12,0,0,1-24,0V153l-3.51,3.52a12,12,0,0,1-17-17l24-24a12,12,0,0,1,17,0Z";
        Data["tablecells"] = "M224,44H32A12,12,0,0,0,20,56V192a20,20,0,0,0,20,20H216a20,20,0,0,0,20-20V56A12,12,0,0,0,224,44ZM44,116H76v24H44Zm56,0H212v24H100ZM212,68V92H44V68ZM44,164H76v24H44Zm56,24V164H212v24Z";
    }

    /// <summary>An icon's outline as SVG path data in a 256 x 256 box, for pictures drawn outside the app's window.</summary>
    public static string? PathData(string name) => Data.GetValueOrDefault(name);
}
