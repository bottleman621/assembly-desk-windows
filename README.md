# Assembly Desk for Windows

## [⬇ Download for Windows](https://github.com/bottleman621/assembly-desk-windows/releases/latest/download/Assembly-Desk-for-Windows.zip)

Extract the zip, then open **AssemblyDesk.exe** in the folder. [Full steps](#set-up). The files listed above are the source code and don’t include the exe.

Type how many of each ammo type you want. Assembly Desk finds each one in Roblox’s Rocket Factory or Munitions Factory menu, clicks **Build** for you and keeps the queue full without passing its limit.

It runs entirely on your PC, with no account and no internet connection. It spends in-game cash. Only use it if the game allows macros. It’s your Roblox account at risk.

> **Test version.** Version 1.9.8 passes its tests on pretend games and real pictures of the menus, but it has not been run on a Windows PC yet. Start with **Check menu**, then one cheap item.

On a Mac? Use [Assembly Desk for Mac](https://github.com/bottleman621/assembly-desk-mac).

## New in 1.9.8

- **Both factories.** It reads the game’s new Rocket Factory and Munitions Factory menus. Choose the building at the top of the app. Each keeps its own order.
- **A longer queue for Munitions ammo.** In the Rocket Factory, ammo that both factories make gets the Munitions Factory’s 39 places on top of the usual 78. Other rockets keep their own places, so both kinds are ordered side by side.
- **Your queue limit.** It starts at 78 and 39 waiting items. Change it at the top after an upgrade in the game.
- **New ammo, prices and build times**, including Decoys x3 and the hypersonic missiles. The estimate counts the faster Munitions line.
- **Faster ordering.** It uses the game’s x5 button and follows the Build button when it moves.

## Set up

Download [**Assembly-Desk-for-Windows.zip**](https://github.com/bottleman621/assembly-desk-windows/releases/latest/download/Assembly-Desk-for-Windows.zip) (about 63 MB).

1. Right-click the zip, choose **Extract All**, and keep every file together in the folder.
2. Open **AssemblyDesk.exe**. If Windows shows “Windows protected your PC”, choose **More info → Run anyway**. The warning appears because the app isn’t signed with a paid certificate.
3. If it asks for the Microsoft Visual C++ Redistributable, choose **Yes**, install it, and open the app again.

Needs 64-bit Windows 10 or 11 and the Roblox desktop player, with the game in English.

## Use it

1. In Roblox, open the **Rocket Factory** or the **Munitions Factory**. Use a large or full-screen window, 1366 × 768 or bigger. The whole menu must be visible, including its bottom edge.
2. In Assembly Desk, choose the same building at the top. Press **Check menu** and switch to Roblox within 6 seconds. This only reads the screen. Compare the result with the game.
3. Order **one** cheap item first. Press **Start → Start countdown**, switch to Roblox and leave the mouse and keyboard alone.
4. If that worked, enter your full order.

**To stop**, press Esc or any other key, click, switch apps, or push the pointer into the top-left corner of the main screen. Requests the game already accepted stay in its queue.

## How it orders

It sends one test click per ammo type, then fills the queue, five at a time where it can. It refills when the queue drops to 21, or sooner if the rest of the order fits. Munitions ammo is topped up earlier, because its line is faster. After each round of clicks it checks the game’s own numbers. If the game skipped clicks, the app waits to be sure, puts them back in the order and clicks more slowly. If a click can’t be confirmed, it stops and shows how many to check.

If the storage number can’t be read for a while, the app keeps its own count and checks everything once the number is back.

The listed prices are from a 50% off event. The app goes on when a sale ends, but it never pays more than twice the listed price. Before you start, it shows the most your order can cost. A few new types have no known build time yet, so an order with them shows no estimate.

## If something goes wrong

Press **See why** next to the message, or **Debug** at the top. **Copy report** copies the explanation as text, without pictures or player names.

- **Couldn’t find the factory:** open the building you chose in the app, make the window larger, keep the whole menu visible, and turn off HDR and screen color filters.
- **Another window would receive the click:** move that window or overlay away from the game.
- **The mouse moves but nothing is ordered:** check your game cash. If Roblox runs as administrator, start it normally.
- **Couldn’t find an item:** select it in the game yourself and try again.
- **Roblox lost its connection:** rejoin the game, compare storage with the last count the app shows, and add back what is missing. Items still in the queue may be lost.

Runs are saved in `%LOCALAPPDATA%\Assembly Desk\Runs`. Pictures in there can show other players’ names. They stay on your PC, and **Delete history** removes them. Your queue limits are in the folder above it.

## For developers

`./build.sh` tests and packages the app on macOS or Linux with the .NET 10 SDK. Set `FRAMES` to a folder made by `Tools/ExportFrames.swift` to include the tests with a recording of the old menu. Screen capture, mouse input and stop keys are in `src/App/GameScreen.cs` and `Native.cs` and can only be tested on Windows. Text recognition uses RapidOcrNet with PaddleOCR models (Apache 2.0), ONNX Runtime, Avalonia and SkiaSharp (MIT).
