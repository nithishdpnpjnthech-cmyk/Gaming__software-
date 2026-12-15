# GCMS remote commands: user guide

For the cafe Owner and Managers. Applies to release 1.0.2-rc13.

## Before you start

- **The server must have the RC13 database update.** Without it, Player message, Launch game, Enter maintenance, Exit maintenance, Refresh configuration, Close approved app and Update client fail with a server error. See the RC13 release notes.
- Sign in as **Owner** or **Manager**. Cashiers cannot send commands.
- Open **Remote commands**, choose one PC or several, type a **reason** (saved in the audit log), then choose the command.

## Reading the result

| Status shown | Meaning | What to do |
|---|---|---|
| QUEUED | The PC is offline. The command waits for it to reconnect. | Wait, or check the PC. It expires after 5 minutes. |
| DISPATCHED (awaiting receipt) | Sent to the PC. It has not answered yet. | Wait a few seconds. |
| DELIVERED | The PC received it and is working on it. | Wait for the result. |
| APPLIED | The PC confirmed it was done. | Nothing. |
| SCHEDULED | A restart or shutdown was accepted but has not been proven yet. | Watch the PC. A restart is confirmed when the PC comes back after a real reboot. |
| FAILED / REJECTED | It did not happen. The message says why. | Read the message, fix the cause, send again. |
| UNSUPPORTED | This PC cannot do it. | For Sleep or Hibernate, check the Windows power settings. |
| UNKNOWN | It may or may not have happened. | **Check the PC before sending it again.** |
| EXPIRED | It was not carried out in time. | Send it again if still needed. |

A command is never shown as successful just because it was sent.

## One thing at a time

While Restart, Shut down, Sleep, Hibernate, Update client, Enter maintenance or Exit maintenance is running on a PC, other commands that change that PC are greyed out. **Refresh status, Lock, Player message and Wake** stay available. "Commands in progress" shows what is running and for how long.

## The commands

| Command | What it does | Conditions | If it fails |
|---|---|---|---|
| Refresh status | Asks the PC to report now. | PC online. | Check the Agent service and network on the PC. |
| Lock | Shows the Lock Screen with "Locked by Administrator". | Any time. | Check the Lock Screen is running. |
| Unlock | Removes an administrator lock. | An active paid session. | Start or resume the session first. |
| Player message | Shows your text on the PC (up to 500 characters). APPLIED means it was really on screen. | Lock Screen running. Not during maintenance. | Tell the player in person. |
| Enter maintenance | Unlocks the PC for a technician for **30 minutes**. | No active or paused session. | End or move the session first. |
| Exit maintenance | Locks the PC again. | PC in maintenance. | Check the PC's screen. |
| Refresh configuration | Re-reads the approved games and branding. The result says how many games were added, removed or changed. | PC online. | Check the server connection. |
| Launch game | Starts an approved game. Enter the game's ID. | Active session; game approved for that PC and installed there. | Check the game's path in the catalog, then Refresh configuration. |
| Close approved app | Closes a running approved game. Enter its title, ID or program path. **The game is closed even if the player has not saved.** | Game is in the approved catalog. | Check the name against the catalog. |
| Update client | Installs a signed client package from an HTTPS address. | No active session; see "Update client" below. | Install with Client Setup on the PC instead. |
| Restart / Shut down | Restarts or powers off Windows. | No active session. | Check the PC. |
| Sleep / Hibernate | Suspends Windows. | No active session; Windows must allow it. | These can end as UNKNOWN because the server cannot see whether the PC slept. |
| Wake | Sends a Wake-on-LAN packet. | Wake-on-LAN enabled in the PC's BIOS and network adapter, same LAN. | Turn the PC on by hand. |

Session actions (start, pause, resume, extend, end) are on the **Sessions** page, not here, because they affect billing.

## After you lock a PC

Starting a session does **not** remove an administrator lock. The PC list shows "Locked by administrator". Start the session, then send **Unlock**.

## Update client

This needs a code-signing certificate, a signed package and the signer's thumbprint set on each PC. None of these exist yet, so use Client Setup to update PCs. See [certificates and enrollment](GCMS_CERTIFICATES_AND_ENROLLMENT.md).

## Known limits

- A PC runs commands one after another. A long one (Update client, or Launch game, up to 10 seconds) delays the next.
- Remote maintenance ends after 30 minutes and the PC locks again, but the dashboard can still show Maintenance until you send Exit maintenance. It is also not remembered if the Agent service restarts.
- "Request staff" on the player's screen does not send an alert to the dashboard. Players should call a staff member.
