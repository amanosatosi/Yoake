# Automation appearance performance

The baseline is the Windows NativeAOT package from Yoake commit `6f63400`.
The local Windows probe ran three fresh profile processes using the exact
[GitHub Actions package](https://github.com/amanosatosi/Yoake/actions/runs/46213929435).

| Baseline, milliseconds | Run 1 | Run 2 | Run 3 | Median |
|---|---:|---:|---:|---:|
| Process launch to first dispatcher checkpoint | 775.5 | 878.3 | 754.7 | 775.5 |
| Process launch to the final profile autoload fixture | 615.8 | 696.7 | 596.2 | 615.8 |

The launch-to-autoload value includes startup overlap. It measures the
profile's last fixture, before command publication. The probe observes
files on a 5 ms timer, so these figures are suitable for an order-of-magnitude
comparison on the same machine. The old package did not expose the
Automation menu to the local UI Automation probe. The baseline therefore
has no equivalent first- and repeated-opening samples.

Run the same external probe against the new portable package with
`ci/benchmark_automation_menu.ps1 -Executable <Yoake.exe> -Output <folder> -StartupOnly`.
The packaged `--verify-ui-automation-appearance` check measures first and
subsequent native popup openings, resource preparation and preview layout.
It also produces the default, KFX and dialog previews in the
`Yoake-Automation-appearance-verification` artifact. Preparation is a new
phase. The old menu did not prepare appearance resources.

The separate native-provider benchmark measures cold script loading and
KFX invocation using its existing representative workloads. Its
`Automation-performance` artifact can be compared with the equivalent
artifact from the baseline run. Popup timings and script runtime timings
measure different workloads.
