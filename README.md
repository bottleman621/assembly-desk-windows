# Assembly Desk for Windows

## [⬇ Download for Windows](https://github.com/bottleman621/assembly-desk-windows/releases/latest/download/Assembly-Desk-for-Windows.zip)

Extract the zip, then open **AssemblyDesk.exe** in the folder. [Full steps](#set-up). The files listed above are the source code and don’t include the exe.

Type how many of each ammo type you want. Assembly Desk opens the right tab in Roblox’s Rocket Works menu, clicks **Assemble** for you and keeps both assembly lines busy without passing the 63-item queue limit.

It runs entirely on your PC, with no account and no internet connection. It spends in-game cash. Only use it if the game allows macros. It’s your Roblox account at risk.

> **Test version.** Version 1.8 passes its tests on pretend games and real pictures of the menu, but it has not been run on a Windows PC yet. Start with **Check menu**, then one cheap item.

On a Mac? Use [Assembly Desk for Mac](https://github.com/bottleman621/assembly-desk-mac).

## New in 1.8

- **Sales no longer stop it.** A lower price is accepted if it matches the discount on the button, such as “$1,550 -50%”. Any other price is never clicked.
- **It keeps its own count.** If the storage number can’t be read for a while, the app goes on counting and checks everything once the number is back. It sends at most 63 clicks this way, then waits.
- **It notices a lost connection.** If the queue says IDLE with items still waiting, it stops clicking at once and ends the run after two minutes. If Roblox shows “Disconnected”, it stops within seconds.
- **You choose what gets made first.** Use the arrows in **Your order**.
- **Debug page.** It explains how each of the last 20 runs ended and what to do next.

## Set up

Download [**Assembly-Desk-for-Windows.zip**](https://github.com/bottleman621/assembly-desk-windows/releases/latest/download/Assembly-Desk-for-Windows.zip) (about 63 MB).

1. Right-click the zip, choose **Extract All**, and keep every file together in the folder.
2. Open **AssemblyDesk.exe**. If Windows shows “Windows protected your PC”, choose **More info → Run anyway**. The warning appears because the app isn’t signed with a paid certificate.
3. If it asks for the Microsoft Visual C++ Redistributable, choose **Yes**, install it, and open the app again.

Needs 64-bit Windows 10 or 11 and the Roblox desktop player, with the game in English.

## Use it

1. In Roblox, open **Rocket Works → Assembly Control**. Use a large or full-screen window, 1366 × 768 or bigger. The whole menu must be visible.
2. In Assembly Desk, press **Check menu** and switch to Roblox within 6 seconds. This only reads the screen. Compare the result with the game.
3. Order **one** cheap item first. Press **Start → Start countdown**, switch to Roblox and leave the mouse and keyboard alone.
4. If that worked, enter your full order.

**To stop**, press Esc or any other key, click, switch apps, or push the pointer into the top-left corner of the main screen. Requests the game already accepted stay in its queue.

## How it orders

It sends one test click per ammo type, then bursts of up to 31 until the queue is full. It refills when the queue drops to 21, or sooner if the rest of the order fits. After each burst it checks the game’s own counters. If the game skipped clicks, the app waits to be sure, puts them back in the order and clicks more slowly. If a click can’t be confirmed, it stops and shows how many to check.

Build times assume both lines are busy and use the times shown in the original recording. The cost shown is at normal prices, so during a sale you pay less.

## If something goes wrong

Press **See why** next to the message, or **Debug** at the top. **Copy report** copies the explanation as text, without pictures or player names.

- **Couldn’t detect Rocket Works:** make the window larger, keep the gold top border visible, and turn off HDR and screen color filters.
- **Another window would receive the click:** move that window or overlay away from the game.
- **The mouse moves but nothing is ordered:** check your game cash. If Roblox runs as administrator, start it normally.
- **Can’t find an item:** scroll to its Assemble button yourself and try again. The app stops if the price has changed and it isn’t a sale.
- **Roblox lost its connection:** rejoin the game, compare storage with the last count the app shows, and add back what is missing. Items still in the queue may be lost.

Runs are saved in `%LOCALAPPDATA%\Assembly Desk\Runs`. Pictures in there can show other players’ names. They stay on your PC, and **Delete history** removes them.

## For developers

`./build.sh` tests and packages the app on macOS or Linux with the .NET 10 SDK. Set `FRAMES` to a folder made by `Tools/ExportFrames.swift` to include the recording tests. Screen capture, mouse input and stop keys are in `src/App/GameScreen.cs` and `Native.cs` and can only be tested on Windows. Text recognition uses RapidOcrNet with PaddleOCR models (Apache 2.0), ONNX Runtime, Avalonia and SkiaSharp (MIT).
