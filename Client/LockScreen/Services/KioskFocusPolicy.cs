namespace GamingCafe.LockScreen.Services;

public enum KioskFocusAction { ActivateKiosk, ActivateDialog, LeaveAlone }

/// <summary>
/// The locked kiosk brings itself to the front every second. While one of its own dialogs is open (maintenance
/// password, Admin Recovery, Add time) that must not happen: it moves the keyboard out of the dialog.
/// </summary>
public static class KioskFocusPolicy
{
    public static KioskFocusAction Decide(bool dialogOpen, bool foregroundIsOurs) =>
        !dialogOpen ? KioskFocusAction.ActivateKiosk
        : foregroundIsOurs ? KioskFocusAction.LeaveAlone
        : KioskFocusAction.ActivateDialog;
}
