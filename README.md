# Hail The BTR
A mod for SPT 4.1.7/5.0.1 that allows you to hail the BTR, have it stop, and board it.

> Still in development. Some features still need more in-game testing.

## Features

- **Hail the BTR:** Use the 'Cooperation' gesture prompt to call out to the BTR and hail it.
- **Configurable:** Adjust stopping time, braking duration, hailing range, and more.
- **Taxi integration:** Order a ride while the BTR is stopped and have it continue its route.
- **Voice line and gesture:** Your character can say its 'Stop' voice line and perform a wave to hail.

## Configuration

| Setting | Default | Description |
|---|---|---|
| Enabled | `true` | Enables or disables the mod. |
| Skip wait on hailed rides | `true` | Skips the next regular stop when you've ordered a ride while the BTR is stopped. |
| Stop seconds | `40` | How long the BTR waits after being hailed. |
| Brake seconds | `3` | How long the BTR takes to slow down. |
| Hail range | `40` | Maximum distance required to hail the BTR, in meters. |
| Play voice line | `true` | Plays the "Stop" voice line when hailing. |
| Play gesture | `true` | Performs the hand gesture when hailing. |

### Debug Settings

| Setting | Default | Description |
|---|---|---|
| Instant BTR spawn | `false` | Forces the BTR to spawn right after a raid begins. Requires setting before entering a raid. |
| Regular stop seconds | `0` | Overrides the duration of regular BTR stops. `0` is the game's default. |

### Footnote

Going forward, I will no longer be vibe-coding with my mods. Most of it has felt rather empty and soulless, and it makes me somewhat ashamed to work on something when I barely understand its inner workings.

It will likely take me a while to learn C#, so in the meantime, you're free to create forks, fix or develop the mods further, or even steal any of the ideas from them for your own mods. ;)
