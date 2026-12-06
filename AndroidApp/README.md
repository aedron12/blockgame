# Little Blocks for Android

Little Blocks is a touch-controlled block-world game built with .NET MAUI. This Android version uses a fixed diagonal camera, streamed procedural world chunks, and BepuPhysics for collisions and falling blocks.

## Requirements

- .NET 10 SDK with the `maui-android` workload
- Android SDK and Java SDK configured for .NET MAUI
- An Android emulator or a connected device for installation and play

## Build and install

From the `AndroidApp` directory, build the Android app:

```powershell
dotnet build .\LittleBlocks.Android.csproj -f net10.0-android
```

To install it on a running emulator or connected device:

```powershell
dotnet build .\LittleBlocks.Android.csproj -f net10.0-android -t:Install
```

After installation, open **Little Blocks** from the device's app launcher.

## How to play

- Drag the joystick in the lower-left area to walk. Movement follows the screen directions, and diagonal movement is speed-limited.
- Tap **Talk** in the lower-right area to interact with a nearby character. Some characters will join and follow you.
- Explore the block-world as new areas stream in, with towers, characters, and wandering snails.
- Walk into a tower to topple it. Its blocks scatter and fall; buildings and loose blocks use physics-based collisions.
- Watch for arrows fired from nearby towers. You start with 1,000 health points, and each arrow hit removes 100.

## Audio

The game plays a bundled ambient music loop and sound effects for arrow launches, player impacts, and tower collapses. Audio stops when the app is backgrounded and starts again when the game is shown.
