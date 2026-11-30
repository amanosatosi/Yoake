# Automation appearance performance

The baseline is the Windows NativeAOT package from Yoake commit `6f63400`.
The local Windows probe ran three fresh profile processes using the exact
[GitHub Actions package](https://github.com/amanosatosi/Yoake/actions/runs/46213929435).

The comparison uses the packaged Automation build at `f8c2fb0` on the same
machine, with a fresh profile on each launch.

| Milestone, milliseconds | Build | Run 1 | Run 2 | Run 3 | Median |
|---|---|---:|---:|---:|---:|
| First dispatcher checkpoint | Baseline | 775.5 | 878.3 | 754.7 | 775.5 |
| First dispatcher checkpoint | Automation build | 1,115.4 | 757.2 | 658.1 | 757.2 |
| Final profile autoload fixture | Baseline | 615.8 | 696.7 | 596.2 | 615.8 |
| Final profile autoload fixture | Automation build | 1,151.8 | 572.2 | 501.9 | 572.2 |

The launch-to-autoload value includes startup overlap. It measures the
profile's last fixture, before command publication. The probe observes
files on a 5 ms timer, so these figures are suitable for an order-of-magnitude
comparison on the same machine. The samples vary considerably across
launches. The old package did not expose the
Automation menu to the local UI Automation probe. The baseline therefore
has no equivalent first- and repeated-opening samples.

Run the same external probe against the new portable package with
`ci/benchmark_automation_menu.ps1 -Executable <Yoake.exe> -Output <folder> -StartupOnly`.
The packaged `--verify-ui-automation-appearance` check measures first and
subsequent native popup openings, resource preparation and preview layout.
It also produces the default, KFX and dialog previews in the
`Yoake-Automation-appearance-verification` artifact. Preparation is a new
phase. The old menu did not prepare appearance resources.

The first [Automation acceptance run](https://github.com/amanosatosi/Yoake/actions/runs/46438810571)
reported 7.161 ms to open the popup initially. The five repeated opens took
4.192, 6.723, 4.872, 3.267 and 3.049 ms. Native preview layout took 2.139 ms.
External appearance preparation during app autoload took 61.773 ms of
elapsed worker time. Preparing the preview resources after autoload took
0.834 ms and reused already validated definitions.

The separate native-provider benchmark measures cold script loading and
KFX invocation using its existing representative workloads. Its
`Automation-performance` artifact can be compared with the equivalent
artifact from the baseline run. Popup timings and script runtime timings
measure different workloads.

| Karaoke Templater fixture | Baseline load | Automation build load | Baseline first invocation | Automation build first invocation |
|---|---:|---:|---:|---:|
| 100 songs | 45.044 ms | 53.562 ms | 1,669.630 ms | 1,399.532 ms |
| 400 songs | 46.348 ms | 38.223 ms | 7,423.161 ms | 5,898.416 ms |

These are separate GitHub runner samples. They measure fixture behavior and
do not isolate performance changes caused by the appearance work.
