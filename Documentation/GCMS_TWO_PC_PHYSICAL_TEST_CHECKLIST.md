# GCMS 1.0.2-rc13: two-PC physical test checklist

**PC1** = server and Admin dashboard. **PC2** = gaming PC. Nothing below has been run yet. Write Pass or Fail and a note for each line. Do not install the Client Agent on PC1.

## Setup

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | PC1: back up the database, apply the RC13 database update, start the server. | Server starts with no "pending migrations" message. | |
| 2 | PC1: sign in to the dashboard. | Dashboard loads. | |
| 3 | PC2: run the RC13 Client Setup as administrator over the existing install. | Setup completes. No second PC appears in the dashboard. | |
| 4 | PC2: restart Windows and sign in. | Lock Screen starts by itself; "Station service: Connected". | |
| 5 | PC1: open the device list. | PC2 is online with version 1.0.2.13. | |

## Sessions

| # | Step | Expected | Result |
|---|---|---|---|
| 6 | Start a session on PC2. | PC2 unlocks; timer counts down. | |
| 7 | Pause, then resume. | PC2 locks, then unlocks; time does not run while paused. | |
| 8 | Extend the session. | New time shows on PC2. | |
| 9 | PC2: press "Ask for extension". | The request appears on PC1 within 2 seconds with station and time left. | |
| 10 | Approve it, then ask again and reject it. | PC2 shows each answer. | |
| 11 | End the session. | PC2 locks; bill is correct. | |

## Remote commands

Note the time from pressing send to the result for 12 to 15.

| # | Step | Expected | Result |
|---|---|---|---|
| 12 | Refresh status. | APPLIED within 2 seconds. | |
| 13 | Lock. | PC2 shows "Locked by Administrator" on one line; APPLIED within 2 seconds. | |
| 14 | Start a session while locked, then Unlock. | Start warns that the PC stays locked; Unlock unlocks. | |
| 15 | Player message, during a session and on the Lock Screen. | Message is visible within 2 seconds and stays about 60 seconds; APPLIED. | |
| 16 | Enter maintenance with a session active. | Refused. | |
| 17 | Enter maintenance with no session. | PC2 unlocks for maintenance. | |
| 18 | Exit maintenance. | PC2 locks. | |
| 19 | Add an approved game in the catalog, Refresh configuration. | Result says 1 added. | |
| 20 | Launch game during a session. | Game starts. | |
| 21 | Close approved app. | Game closes. | |
| 22 | Restart. | SCHEDULED, then APPLIED after PC2 is back. | |
| 23 | Shut down, then Wake. | PC2 turns off; Wake turns it on if Wake-on-LAN is set up. | |
| 24 | Sleep and Hibernate. | PC2 suspends, or UNSUPPORTED. UNKNOWN is possible. | |
| 25 | Update client. | Expected to fail (no signed package). Skip. | |

## Connection and recovery

| # | Step | Expected | Result |
|---|---|---|---|
| 26 | Unplug PC2's network for 1 minute, send Lock, plug it back. | QUEUED, then applied within about 15 seconds of reconnecting. | |
| 27 | Restart the server while PC2 is running. | PC2 reconnects by itself within about 30 seconds. | |
| 28 | Restart PC2 during a session. | Session and remaining time are restored. | |
| 29 | PC2: open Emergency Maintenance. | Cursor is in the password box; Backspace, Tab, Enter and Escape work; "Show password" works. | |
| 30 | PC2: open the Recovery Center and unlock it. | Same as 29. | |
| 31 | PC2: check the Lock Screen at its normal resolution and Windows scaling. | No clipped or wrapped headings or buttons. | |
| 32 | PC1: open Remote commands history and the audit log. | Every command above is listed; no "denied" security events for them. | |
