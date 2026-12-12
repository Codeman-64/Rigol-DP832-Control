# Third-party notices

Rigol DP832 Control includes or uses the following third-party components.
Each remains under its own licence.
Rigol DP832 Control itself is under GPL-3.0-or-later with a VISA additional permission (see README and LICENSE).
The licences below are compatible with it.

## ScottPlot
- Used for: the graphs (ScottPlot.WPF 5.1.59)
- Copyright (c) Scott Harden / Harden Technologies, LLC
- Licence: MIT. https://github.com/ScottPlot/ScottPlot/blob/main/LICENSE
- ScottPlot uses SkiaSharp (MIT, Copyright (c) Microsoft Corporation) for drawing.

## DSEG7 Classic font
- Used for: the seven-segment readouts (DSEG7 Classic Bold, embedded in the program)
- Copyright (c) 2017 keshikan (https://www.keshikan.net)
- Licence: SIL Open Font License 1.1. The full text is in `Fonts/DSEG-LICENSE.txt`,
  which is copied next to the program and included in the release ZIP.
- https://github.com/keshikan/DSEG

## IVI VISA.NET (IviFoundation.Visa 8.0.2)
- Used for: talking to the supply through the installed VISA library
- Copyright (c) IVI Foundation, Inc, 2011-2025. All Rights Reserved.
- Licence: IVI Foundation licence agreement.
  https://www.nuget.org/packages/IviFoundation.Visa/8.0.2/License
- The VISA library itself (NI-VISA, R&S VISA, etc.) is not included; it is installed
  separately under its vendor's own licence.

## .NET
- The self-contained release includes the .NET 10 runtime.
- Copyright (c) .NET Foundation and Contributors. Licence: MIT.
  https://github.com/dotnet/runtime/blob/main/LICENSE.TXT
