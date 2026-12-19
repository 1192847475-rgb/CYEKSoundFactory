# Audio components

- [NAudio.Core and NAudio.WinMM 2.2.1](https://github.com/naudio/NAudio/tree/v2.2.1) provide Windows playback, biquad filters and WDL resampling. See NAudio-LICENSE.txt.
- [SoundTouch.Net 2.3.2](https://github.com/owoudenberg/soundtouch.net) provides independent time and pitch processing. Distributed as a replaceable DLL under LGPL 2.1 or later. See COPYING.
- [libsndfile](https://github.com/libsndfile/libsndfile) is loaded as a replaceable x64 DLL from the [SoundFile 0.13.1 Windows wheel](https://pypi.org/project/soundfile/0.13.1/). See COPYING and LICENSE. Prepare.ps1 checks the wheel SHA-256 before extracting the native library and notices.

This build is for personal development. For redistribution, review upstream licenses, including the codecs in the selected libsndfile build, and provide corresponding source where required. No third-party samples or DAW components are included.
