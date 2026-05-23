# AutoClicker

A simple auto-clicker for Windows that triggers clicks when a target pixel color appears on screen.

> **Platform:** Windows only (built with WPF / .NET 10).

## Status: Beta

The current beta release supports detecting **a single pixel** of a specific color (with adjustable tolerance) at a chosen screen location.

## Features (Beta)

- Pick a target color with the built-in eyedropper
- Adjust color matching tolerance
- Overlay window to visualize the search area
- Automatic clicking when the target pixel is found

## Planned (Full Release)

- Search for a **specific image** within a configurable X/Y range on screen (instead of just one pixel)

## Requirements

- Windows 10 / 11
- .NET 10 Desktop Runtime

## Build

Open `AutoClicker.sln` in Visual Studio or JetBrains Rider, or run:

```
dotnet build AutoClicker.sln -c Release
```
