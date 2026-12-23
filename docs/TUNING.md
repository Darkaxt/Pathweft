# Tuning in Performance (S240)

Owner (2026-12-23), on power plans, processor tuning and graphics overclocking: "the other 3 elements are related and fit in the Perfomance module". Rows P06, P19 and P20 of audit issue 264. Taken over from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit, GPUOverclockController.cs, WindowsPowerPlanController.cs, Overclocking/Amd), for any PC, not only Lenovo ones.

## Requirements

| ID | Requirement |
| --- | --- |
| TUNE-01 | Power plans. Performance, CPU has the Windows power plan: every plan of the PC by its name, the active one marked; choosing one makes it active and reads it back. A plan that another program made active shows within one refresh. |
| TUNE-02 | Plans by power mode. On a laptop whose power modes Pathweft controls, each mode can have a plan ("Leave as it is" at first), and a Custom preset one of its own that wins over the mode's. It is set when the mode is reached by whatever way, once; a plan chosen by hand afterwards stays until the next change. A plan that is gone is left out and named. A plan based on Balanced keeps the Windows power mode (the overlay) that follows the laptop's mode; other plans have none. |
| TUNE-03 | Processor, any PC. For the active plan, plugged in and on battery apart: boost (the values Windows knows on this PC), maximum processor state, energy preference. Each shows Windows' own value; Undo puts back what was there before Pathweft's first change of that plan. Nothing is written before the user changes a value. |
| TUNE-04 | Graphics overclocking, off at first. Core and memory offset, and a voltage limit or a fixed voltage, within the ranges the NVIDIA driver reports; without a reported range the control is not offered. A change is tried first: it is active for 30 s and goes back by itself unless the user presses Keep, also when Pathweft or the screen stops in that time. |
| TUNE-05 | Keeping it. A kept overclock is set again at sign-in and after the card comes back (sleep, restart, Hybrid mode), never while the card sleeps or is being kept asleep. After a start of Windows that did not end properly while an overclock was active it stays off and a line says why. Refused or failed: nothing is claimed, the values the driver has are shown. Off puts every offset to 0 and frees the voltage. |
| TUNE-06 | Another program that sets the same values (Legion Toolkit, Vantage, Legion Zone, Legion Space running) is named and Pathweft does not write against it. |
| TUNE-07 | AMD processors: curve offset per core and boost offset as in the toolkit, with TUNE-04's trial and TUNE-05's rule about a start that went wrong. Offered only on processors the toolkit supports. |

## Rulings

- Ruling: an offset is a trial until Keep - the toolkit applies at once - a value that freezes the card would otherwise need a restart in safe mode.
- Ruling: Windows' power mode is still set by the laptop service whatever plan is active - the plan changes a moment after the mode, so leaving it out would lose it when the plan becomes Balanced - on other plans Windows makes no use of it.
- Ruling: processor states and energy preference are written for every kind of core Windows keeps apart (efficiency classes 0 to 2), the page shows the first - a limit on one kind only would look set and not work.
- Ruling: ranges only from the driver, not the toolkit's fallbacks (-500 to 500, -3000 to 3000 MHz) - an unknown range is no permission - cards whose driver reports none cannot be set.
- Ruling: TUNE-07 is a stage of its own (S245), after S240 - a feature apart from the others, on a driver of its own (PawnIO, inside the hardware service) - it ships later than the rest. None of the test PCs has such a processor: it can only be checked with fakes, and the release notes say so.

## Safety of the checks

Checks never call the driver, a power plan or the processor for real: plans, plan values, the NVIDIA driver and the AMD interface are behind interfaces with fakes. A real overclock is tried only by the owner.

## Review Focus

- The screen goes black during the trial: it goes back without any window.
- Pathweft closes during the trial.
- Two graphics cards; a card that sleeps when the page opens (reading must not wake it).
- A plan deleted between listing and choosing.
- The PC goes on battery during a trial.
