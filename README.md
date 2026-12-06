# Little Blocks, Big Feelings

A tiny Windows game made with the built-in .NET 8 Windows Forms drawing tools and
BepuPhysics 2.4 for 3D rigid-body simulation. No separate game-engine install is needed;
the physics package is restored automatically by the .NET SDK.

## Run

Install the .NET 8 SDK on Windows, open this folder in a terminal, and run:

```powershell
dotnet run
```

## Play

- **W/S** to walk forward or backward; **A/D** to turn the avatar and trailing camera.
- Explore a procedurally generated world of pastel block houses, castles, and tall towers.
- Watch for arrows fired from tower tops as you travel nearby; bump towers to topple and scatter their blocks.
- Start with 1,000 hit points; each arrow hit costs 100.
- Push loose blocks and collide with buildings using 3D rigid-body physics.
- Arrows follow ballistic paths and collide with the world.
- Walk through doorways beneath raised block lintels.
- Walk up to a character and press **E** to chat and invite them along.
- Meet characters with different personalities and build a little following.
- Hear procedurally generated sequenced-electronic ambience, arrow launches and impacts, and tower-collapse effects.

Audio is mixed in real time using NAudio. If Windows has no available audio
output device, the game displays a warning and continues without sound.
# Android remake

The Android remake is in [AndroidApp](./AndroidApp/README.md). It is a .NET MAUI Android app with touch controls, BepuPhysics collisions and collapsing blocks, procedural music and sound effects, procedural map chunks, towers, friends, and wandering snails.

my change