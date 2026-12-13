using OpenMusic.Core;

namespace Songless.Mobile.Pages;

public sealed partial class SettingsSheet
{
    /// <summary>One service's account alone, without the way back into the settings: for the introduction.</summary>
    public static SettingsSheet ForAccount(ProviderId id)
    {
        var sheet = new SettingsSheet { _alone = true };
        sheet._pages[0] = (id.DisplayName(), c => sheet.Account(c, id));
        sheet.Write();
        return sheet;
    }
}
