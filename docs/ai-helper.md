# AI helper

Ask an AI about your tune and your logs, without leaving RayTuned. It looks things up in the open tune, the logs and the car's history,
explains what it sees, and can suggest changes. **You see every change and choose what goes in.**

![The chat, beside a log](screenshots/ai-chat.png)

It's off until you turn it on. RayTuned has no AI of its own. The chat runs on [Google Antigravity](https://www.antigravity.google/),
with your own account, and what you can ask for depends on your Antigravity plan. You can also
[connect an AI app you already use](#use-your-own-ai-app-instead).

> An AI makes mistakes, and it sounds just as sure when it does. The limits below stop the worst of them. They can't tell whether a
> change is right for your engine. What goes in the car is your call, at your own risk.

## Set up the chat

1. Select **Ask AI** at the top right, or press `Ctrl+I`. Select **Turn it on**, and read what it says about your data.
2. The chat needs Antigravity's command-line program. It comes from Google and is separate from the Antigravity app. If it isn't on your
   PC, RayTuned shows you the line to install it with. Open PowerShell, paste the line, press Enter, then select **I've installed it**.
3. If RayTuned asks you to sign in, select **Sign in**. Google's program opens your browser, and you sign in there with your own Google
   account. If you're already signed in to the Antigravity app on this PC, you may not be asked.
4. Fill in the car under **Options**, **AI helper**: fuel, intake, boost solenoid and so on. An AI that doesn't know about an
   aftermarket part gives bad advice. If you keep notes about the car in a text file, share it there too. The AI can read it, not change
   it.

![The AI helper under Options](screenshots/ai-options.png)

Google decides who can use Antigravity. At the time of writing you have to be 18 or older and in a country it's offered in.

## Ask it

Open the tune **the car is running now** first. Three full-throttle pulls with the engine warm tell the AI the most, and the automatic
channel set logs everything it needs.

| To ask about | Do this |
|---|---|
| Anything | Type in the chat. `Enter` sends, `Shift+Enter` starts a new line |
| Your newest log, or what to do next | Use the buttons above the text box |
| A log you just recorded | Select **Ask AI about this log** in the bar at the bottom |
| Something the log check found | Select **Ask AI about this** beside it on the Logs page |
| Cells in a table | Select them, then **Ask AI about these cells** in the details panel |

The small gray lines show what it looked at. The square button stops an answer. The **+** starts a new chat, and the AI forgets the old
one. Under **…** you can pick another model, if your account has more than one, and copy the chat.

## Review a change

When the AI suggests a change, it shows up in the chat. Select **Review**.

![Reviewing a change](screenshots/ai-review.png)

The window shows each table before and after, why the AI wants to change it, and the log it went by. Untick what you don't want, then
select **Put it in the tune**, or **Skip it all**. The AI can see which.

What you accept is an edit like any other: one undo takes it back out, and nothing reaches the car until you save the tune and flash
it. Save it as a new revision, log it, and ask again.

## What it can do

| It can | It can't |
|---|---|
| Read any table in the open tune, stock and earlier versions included | Open, save or delete a file |
| Read the logs in RayTuned's log folder, and others you open on the Logs page | See the rest of your PC through RayTuned |
| Read the car's [history](history.md) and the notes file you share | Connect to, read from or write to the car |
| Suggest changes for the **2015–2021 WRX (2.0 L)** | Change the tune by itself |

For every other car it can read and explain, and changes are up to you.

## The limits

Before it can suggest anything, the AI has to read RayTuned's tuning guide for this engine. After that, RayTuned checks every
suggestion against fixed limits. One that goes past them never reaches you, and the AI is told why.

| | |
|---|---|
| **Normal tables only** | It can read [maps 2 to 4](map-switching.md), the [ethanol map](flex-fuel.md) and the [launch control](launch-control.md), [rolling launch](rolling-launch.md), [boost by gear](boost-by-gear.md) and [pops and bangs](pops-and-bangs.md) settings, but not change them. It can't turn the [DAM warning light](dam-warning-light.md) on or off either |
| **One kind at a time** | A revision changes the MAF, fueling, timing or boost control. Not two of them, so the next log says what helped |
| **Adding power** | Only with **three clean pulls** logged on this revision, no log of it that shows knock or lean fuel, and readings in the cells that change |
| **Timing** | 1.0° more at most, 5° less at most, and never rising with load |
| **Boost** | 1.0 psi more at most, up to 19 psi. Nothing raised below 3,000 rpm |
| **Fuel** | 1.0 AFR richer at most. Leaner only with a separate wideband, 0.3 AFR at most |
| **MAF scaling** | Only what the fuel trims in the log support, 10% at most. Nothing in boost without a separate wideband |

Each step is measured from the tune as you last saved it, so asking twice doesn't get twice as much.

A log is **clean** when no full-throttle pull shows knock worth fixing, DAM stays at 1.00, and fuel and boost stay where they should.
A pull with the coolant under 185 °F doesn't count.

## Use your own AI app instead

You can work the other way around too: ask in the Antigravity app, or in another AI app, and review the changes in RayTuned.

1. Under **Options**, **AI helper**, tick **Let an AI app work with RayTuned**.
2. Select **Add to Antigravity**. RayTuned adds itself to Antigravity's settings and leaves the rest of them alone. Restart
   Antigravity, or refresh its MCP servers, and `raytuned` shows up in its list.
3. Leave RayTuned open and ask, for example: *Look at my newest log in RayTuned and tell me what you see.* When it suggests a change, a
   notice comes up in RayTuned.

For another AI app, select **Copy the settings** and paste them into its MCP settings. It has to be an app that can run a local MCP
server on this PC. Only Antigravity's settings have a button so far.

## Your data

The AI sends what it reads, and what you type in the chat, to the company that runs it. That company's terms apply, not RayTuned's.

- RayTuned hands over only what the AI asks for: tables, logs, history, your notes file and the car details you filled in.
- It first takes out VINs, email addresses, and the part of a folder name that has your Windows user name in it.
- You sign in to Google's program, not to RayTuned. RayTuned never sees your account, your password or a key, and saves nothing about
  them. It doesn't save your chats either. Google's program may keep its own record.
- RayTuned itself sends nothing anywhere. Google's program, or your AI app, starts a small copy of `RayTuned.exe` in the background, and
  they talk inside your PC, under your Windows account only.
- In the chat, the AI gets RayTuned's own tools and nothing else. RayTuned turns down commands, files, web searches and everything else
  Antigravity could do on your PC, and tells you when it did. If it can't be sure of that, it closes the chat. An AI app you connect
  yourself follows its own rules.
- Untick the box under **Options** to stop it all at once.

## If it doesn't work

| What you see | What to do |
|---|---|
| "One thing to install first", though you installed it | Close RayTuned and open it again. If that doesn't help, run `agy --version` in PowerShell. It should answer with a number |
| "The chat has stopped" | It says why below that. Select **Start again**. If it keeps happening, run `agy` in PowerShell once and see what it says |
| "RayTuned closed the chat to be safe" | Antigravity did something without asking RayTuned first. Your tune is as it was. Look for an update to both programs |
| A message about a limit or a quota | That's your Antigravity plan. Wait until it resets, or pick another model under **…** |
| The AI says RayTuned isn't open, or the helper is off | Open RayTuned and check **Options**, **AI helper**. Don't run RayTuned as administrator |
| `raytuned` isn't in the AI app's list | Restart the AI app. If you moved `RayTuned.exe`, select **Add to Antigravity** again |
| "Another RayTuned window has the AI helper", or "Not available in this window" | Two copies are open. Close the other one, then untick the box and tick it again |
| "No tune is open" | Open the tune first. The AI can't open files |
| It says it takes three clean pulls | That's the limit doing its job. Log more pulls on this revision |
| RayTuned can't be updated because the file is in use | The AI app is running it. Close the AI app |
