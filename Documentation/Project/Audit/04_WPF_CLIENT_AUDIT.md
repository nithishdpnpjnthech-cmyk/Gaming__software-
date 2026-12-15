# GCMS source audit and development work allocation

Audit date: 14 December 2026. The supplied baseline is inventoried and traced to available source; some detailed behaviors remain unverified. “Needs verification” is not a failure or a claim of completion. Automated and physical acceptance are separate. No application changes were made.

`Client/LockScreen/Styles/ElectricArena.xaml:8` contains all five specified colors; `MainWindow.xaml`, `QuickHudWindow.xaml`, `ExtendSessionWindow.xaml`, `FoodMenuView.xaml` and associated view models exist. `SessionWarningScheduler.cs:15` contains the seven requested defaults. No interactive screenshots, gameplay, DPI, multi-monitor, resource usage, real food purchase or physical station acceptance were performed. Source existence is not proof of functional completion.

## Static WPF action inventory (68 declarations)

Declarative controls only; no physical execution is implied.

- `Client/LockScreen/CustomerAccountPanel.xaml:24` — `<Button Content="SIGN IN" Style="{StaticResource EaPrimaryButton}" Margin="0,18,0,0" Click="SignIn_Click" IsDefault="True" />` — NEEDS VERIFICATION.
- `Client/LockScreen/CustomerAccountPanel.xaml:26` — `<Button Content="Forgot password?" Style="{StaticResource EaLinkButton}" Click="ShowRecovery_Click" DockPanel.Dock="Right" />` — NEEDS VERIFICATION.
- `Client/LockScreen/CustomerAccountPanel.xaml:27` — `<Button Content="New here? Create an account" Style="{StaticResource EaLinkButton}" Click="ShowRegister_Click" />` — NEEDS VERIFICATION.
- `Client/LockScreen/CustomerAccountPanel.xaml:46` — `<Button Content="SEND VERIFICATION CODE" Style="{StaticResource EaPrimaryButton}" Margin="0,16,0,0" Click="Register_Click" />` — NEEDS VERIFICATION.
- `Client/LockScreen/CustomerAccountPanel.xaml:47` — `<Button Content="Back to sign in" Style="{StaticResource EaLinkButton}" Margin="0,12,0,0" HorizontalAlignment="Left" Click="ShowSignIn_Click" />` — NEEDS VERIFICATION.
- `Client/LockScreen/CustomerAccountPanel.xaml:54` — `<Button Content="VERIFY" Style="{StaticResource EaPrimaryButton}" Margin="0,16,0,0" Click="Verify_Click" />` — NEEDS VERIFICATION.
- `Client/LockScreen/CustomerAccountPanel.xaml:56` — `<Button x:Name="BtnResend" Content="Send a new code" Style="{StaticResource EaLinkButton}" Click="Resend_Click" DockPanel.Dock="Right" />` — NEEDS VERIFICATION.
- `Client/LockScreen/CustomerAccountPanel.xaml:57` — `<Button Content="Back" Style="{StaticResource EaLinkButton}" Click="ShowSignIn_Click" />` — NEEDS VERIFICATION.
- `Client/LockScreen/CustomerAccountPanel.xaml:65` — `<Button Content="SEND RECOVERY CODE" Style="{StaticResource EaPrimaryButton}" Margin="0,16,0,0" Click="StartRecovery_Click" />` — NEEDS VERIFICATION.
- `Client/LockScreen/CustomerAccountPanel.xaml:66` — `<Button Content="Back to sign in" Style="{StaticResource EaLinkButton}" Margin="0,12,0,0" HorizontalAlignment="Left" Click="ShowSignIn_Click" />` — NEEDS VERIFICATION.
- `Client/LockScreen/CustomerAccountPanel.xaml:75` — `<Button Content="CHANGE PASSWORD" Style="{StaticResource EaPrimaryButton}" Margin="0,16,0,0" Click="CompleteRecovery_Click" />` — NEEDS VERIFICATION.
- `Client/LockScreen/CustomerAccountPanel.xaml:76` — `<Button Content="Back to sign in" Style="{StaticResource EaLinkButton}" Margin="0,12,0,0" HorizontalAlignment="Left" Click="ShowSignIn_Click" />` — NEEDS VERIFICATION.
- `Client/LockScreen/CustomerAccountPanel.xaml:101` — `<Button Content="START" Style="{StaticResource EaPrimaryButton}" Padding="18,8" Margin="0,6,0,0" IsEnabled="{Binding Available}"` — NEEDS VERIFICATION.
- `Client/LockScreen/CustomerAccountPanel.xaml:110` — `<Button Content="SIGN OUT" Style="{StaticResource EaGhostButton}" Margin="0,16,0,0" Click="SignOut_Click" HorizontalAlignment="Left" />` — NEEDS VERIFICATION.
- `Client/LockScreen/ExtendSessionWindow.xaml:55` — `<Button Content="{Binding ButtonText}" Style="{StaticResource EaPrimaryButton}" Padding="14,6" Margin="0,4,0,0" IsEnabled="{Binding Available}"` — NEEDS VERIFICATION.
- `Client/LockScreen/ExtendSessionWindow.xaml:67` — `<Button Content="CLOSE" Style="{StaticResource EaGhostButton}" DockPanel.Dock="Right" Click="Close_Click" IsCancel="True" />` — NEEDS VERIFICATION.
- `Client/LockScreen/ExtendSessionWindow.xaml:68` — `<Button x:Name="BtnCounter" Content="Ask the counter for +30 min" Style="{StaticResource EaLinkButton}" HorizontalAlignment="Left" Click="Counter_Click" />` — NEEDS VERIFICATION.
- `Client/LockScreen/FoodMenuView.xaml:48` — `<Button Content="{Binding Name}" Tag="{Binding Id}" Click="Category_Click" Margin="0,0,8,6" Padding="14,6" FontSize="12.5" Style="{StaticResource EaChip}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/FoodMenuView.xaml:74` — `<Button Tag="{Binding ProductId}" Click="Add_Click" Style="{StaticResource EaPrimaryButton}" Padding="10,6" FontSize="12" IsEnabled="{Binding Available}">` — NEEDS VERIFICATION.
- `Client/LockScreen/FoodMenuView.xaml:109` — `<Button Content="−" Tag="{Binding ProductId}" Click="Remove_Click" Style="{StaticResource EaGhostButton}" Padding="8,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/FoodMenuView.xaml:111` — `<Button Content="+" Tag="{Binding ProductId}" Click="Add_Click" Style="{StaticResource EaGhostButton}" Padding="7,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/FoodMenuView.xaml:128` — `<Button Content="ORDER · PAY FROM WALLET" Click="Checkout_Click" Style="{StaticResource EaPrimaryButton}" IsEnabled="{Binding CanOrder}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MaintenanceWindow.xaml:28` — `<Button x:Name="Cancel" Content="Cancel" IsCancel="True" Padding="14,7" Margin="0,0,8,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MaintenanceWindow.xaml:29` — `<Button x:Name="Unlock" Content="Unlock" IsDefault="True" Click="Unlock_Click"` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:29` — `<Button DockPanel.Dock="Right" Content="LOCK STATION" Click="Relock_Click" Style="{StaticResource EaPrimaryButton}" Padding="14,6" FontSize="13" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:75` — `<Button Content="Admin recovery" Click="BtnAdminRecovery_Click" Style="{StaticResource EaGhostButton}" FontSize="12" Padding="12,7" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:109` — `<Button x:Name="BtnRequestExtension" Content="ADD TIME" Click="BtnExtend_Click" Style="{StaticResource EaPrimaryButton}" FontSize="16" Padding="26,14" VerticalAlignment="Center" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:123` — `<Button x:Name="BtnViewAvailable" Content="Welcome" Click="BtnSwitchAvailable_Click" Style="{StaticResource EaGhostButton}" Padding="16,8" Margin="0,0,8,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:124` — `<Button x:Name="BtnViewCheckIn" Content="Sign in / Register" Click="BtnSwitchLogin_Click" Style="{StaticResource EaGhostButton}" Padding="16,8" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:147` — `<Button Content="SIGN IN TO PLAY" Click="BtnSwitchLogin_Click" Style="{StaticResource EaPrimaryButton}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:190` — `<Button x:Name="BtnHudExtension" Content="ADD TIME" Click="BtnExtend_Click" Style="{StaticResource EaPrimaryButton}" Padding="10,6" FontSize="11" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:191` — `<Button x:Name="BtnHudGames" Content="Player Hub" Click="BtnHudGames_Click" Style="{StaticResource EaGhostButton}" Padding="10,6" FontSize="11" Margin="0,6,0,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:218` — `<Button x:Name="NavBtnGames" Content="Game library" Click="NavGames_Click" Style="{StaticResource EaNavButton}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:219` — `<Button x:Name="NavBtnSession" Content="Session &amp; time" Click="NavSession_Click" Style="{StaticResource EaNavButton}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:220` — `<Button x:Name="NavBtnFood" Content="Food &amp; drinks" Click="NavFood_Click" Style="{StaticResource EaNavButton}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:221` — `<Button x:Name="NavBtnWallet" Content="Wallet &amp; bill" Click="NavWallet_Click" Style="{StaticResource EaNavButton}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:222` — `<Button x:Name="NavBtnNotifications" Content="Notifications" Click="NavNotifications_Click" Style="{StaticResource EaNavButton}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:223` — `<Button x:Name="NavBtnSupport" Content="Call staff" Click="NavSupport_Click" Style="{StaticResource EaNavButton}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:224` — `<Button x:Name="NavBtnAccount" Content="Account &amp; seat" Click="NavAccount_Click" Style="{StaticResource EaNavButton}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:233` — `<Button Content="ADD TIME" Click="BtnExtend_Click" Style="{StaticResource EaGhostButton}" Margin="0,0,0,8" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:234` — `<Button Content="BACK TO GAME" Click="BtnCloseGames_Click" Style="{StaticResource EaPrimaryButton}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:289` — `<Button Content="ADD TIME" Click="BtnExtend_Click" Style="{StaticResource EaPrimaryButton}" Margin="0,0,10,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:290` — `<Button Content="Return to game" Click="BtnCloseGames_Click" Style="{StaticResource EaGhostButton}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:359` — `<Button Content="REQUEST STAFF" Click="BtnSupportHelp_Click" Style="{StaticResource EaPrimaryButton}" Margin="0,0,10,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/MainWindow.xaml:360` — `<Button Content="Headset / audio issue" Click="BtnSupportHelp_Click" Style="{StaticResource EaGhostButton}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/QuickHudWindow.xaml:62` — `<Button x:Name="BtnAddTimeCompact" Content="+ TIME" Click="RequestExtension_Click" Style="{StaticResource EaPrimaryButton}" FontSize="11" Padding="10,5" VerticalAlignment="Center" Margin="0,0,6,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/QuickHudWindow.xaml:63` — `<Button x:Name="BtnExpand" Content="⌄" Click="ToggleExpanded_Click" Style="{StaticResource HudIconButton}" ToolTip="More" />` — NEEDS VERIFICATION.
- `Client/LockScreen/QuickHudWindow.xaml:64` — `<Button Content="–" Click="Minimize_Click" Style="{StaticResource HudIconButton}" ToolTip="Minimize (shortcut shows or hides the timer)" />` — NEEDS VERIFICATION.
- `Client/LockScreen/QuickHudWindow.xaml:75` — `<Button Content="ADD TIME" Click="RequestExtension_Click" Style="{StaticResource EaPrimaryButton}" FontSize="12" Padding="12,7" Margin="0,0,8,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/QuickHudWindow.xaml:76` — `<Button Content="Player Hub" Click="OpenDashboard_Click" Style="{StaticResource EaGhostButton}" FontSize="12" Padding="12,7" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:25` — `<Button Content="Close &amp; Relock" Click="BtnRelockAndClose_Click" Style="{StaticResource SecondaryDarkButtonStyle}" Padding="12,6" FontSize="11.5" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:48` — `<Button Content="Cancel" Click="BtnCloseOnly_Click" Style="{StaticResource SecondaryDarkButtonStyle}" Margin="0,0,8,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:49` — `<Button x:Name="BtnAuthenticate" Content="Unlock Recovery Controls" Click="BtnAuthenticate_Click" Style="{StaticResource PrimaryCtaButtonStyle}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:79` — `<Button Content="Test HTTPS Connection" Click="BtnTestConnection_Click" Style="{StaticResource SecondaryDarkButtonStyle}" Margin="0,0,8,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:80` — `<Button Content="Save Server Address" Click="BtnSaveEndpoint_Click" Style="{StaticResource PrimaryCtaButtonStyle}" Margin="0,0,8,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:81` — `<Button Content="Reconnect Agent Now" Click="BtnReconnectAgent_Click" Style="{StaticResource SecondaryDarkButtonStyle}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:95` — `<Button Content="Import Public .cer Trust Cert" Click="BtnImportCert_Click" Style="{StaticResource SecondaryDarkButtonStyle}" Margin="0,0,8,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:96` — `<Button Content="Restart Client Agent Service" Click="BtnRestartService_Click" Style="{StaticResource SecondaryDarkButtonStyle}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:114` — `<Button Content="Enter Game Install Mode" Click="BtnEnterInstallMode_Click" Style="{StaticResource PrimaryCtaButtonStyle}" Margin="0,0,8,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:115` — `<Button Content="Scan Folder for Game .exe" Click="BtnScanGames_Click" Style="{StaticResource SecondaryDarkButtonStyle}" Margin="0,0,8,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:116` — `<Button Content="Restore Kiosk Lock" Click="BtnExitInstallMode_Click" Style="{StaticResource SecondaryDarkButtonStyle}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:126` — `<Button Content="Copy Selected Executable Metadata (JSON)" Click="BtnCopyGameJson_Click" Style="{StaticResource SecondaryDarkButtonStyle}" HorizontalAlignment="Left" Margin="0,10,0,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:141` — `<Button Content="Backup &amp; Reset Identity for Re-Enrollment" Click="BtnResetEnrollment_Click" Style="{StaticResource PrimaryCtaButtonStyle}" Margin="0,0,8,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:142` — `<Button Content="Clear Failed Update Staging" Click="BtnClearUpdate_Click" Style="{StaticResource SecondaryDarkButtonStyle}" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:152` — `<Button x:Name="BtnExitCompanion" Content="Exit LockScreen Companion" Click="BtnExitCompanion_Click" Style="{StaticResource SecondaryDarkButtonStyle}" HorizontalAlignment="Left" />` — NEEDS VERIFICATION.
- `Client/LockScreen/RecoveryCenterWindow.xaml:166` — `<Button Content="Export Diagnostic Bundle (.zip)" Click="BtnExportDiagnostics_Click" Style="{StaticResource PrimaryCtaButtonStyle}" HorizontalAlignment="Left" />` — NEEDS VERIFICATION.
- `Client/LockScreen/SessionNotificationWindow.xaml:28` — `<Button Content="Hub" Click="OpenDashboard_Click" Style="{StaticResource EaGhostButton}" Padding="10,6" FontSize="12" Margin="0,0,6,0" />` — NEEDS VERIFICATION.
- `Client/LockScreen/SessionNotificationWindow.xaml:29` — `<Button Content="ADD TIME" Click="RequestExtension_Click" Style="{StaticResource EaPrimaryButton}" Padding="12,6" FontSize="12" />` — NEEDS VERIFICATION.
