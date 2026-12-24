# Transfers: safe overwrite and a queue that survives a restart (S248)

Copies and moves of local and network files (Ferry). The transfer contract before this stage is TRANSFER-01 to
TRANSFER-19 in SPECIFICATION.md; this document amends TRANSFER-04 (an overwritten file was never restored) and
TRANSFER-06 (the queue was in memory only). Issue 58.

| ID | Requirement and acceptance |
| --- | --- |
| TRANSFER-20 | Safe overwrite: a switch on Settings, Transfers, "Keep the old file until the new one is complete", off at first. The new file is written beside the old one under a temporary name and takes its place in one step after it is written and, where verification applies, checked. Cancelled, failed or interrupted before that step, the old file is unchanged and the temporary one is removed. Own permissions of the old file go to the new one. Acceptance: cancel, a changed source, a failed check and a crash each leave the old bytes, dates and permissions; success leaves the new ones and no temporary file. |
| TRANSFER-21 | Every ordinary copy or move is written down while it waits and runs: its items, its destination, and each file that arrived. The record goes when the transfer finishes or is cancelled. Acceptance: a finished, a cancelled and a dismissed transfer leave no record; a record that cannot be written never fails or slows the transfer. |
| TRANSFER-22 | A transfer that Pathweft, Windows or a crash ended is offered at the next start as a card "Interrupted" in Transfers with Continue and Dismiss. Nothing continues by itself. Two running Pathwefts never offer or continue the same transfer. Acceptance: a record left by a killed process is offered once, with the number of files that had arrived. |
| TRANSFER-23 | Continue: files that arrived and are still the same on both sides are counted, not copied again; a half-written file of that transfer is removed and copied again; everything else follows the ordinary rules, questions about existing files included. A move whose copy arrived but whose source was still there removes that source after the same checks. Dismiss removes only half-written files. Acceptance: a copy and a move, interrupted between files, inside a file and just before the removal of a source, end with every file once and none lost. |
| TRANSFER-24 | A transfer that ended with errors, such as a drive that was unplugged, has Try again on its card, which works as Continue. Acceptance: only the missing files are copied. |

## Rulings

- Ruling: a half-written file is removed only if it is the very file that transfer made (volume and file number) and its source is still there unchanged - a file put in its place, or the only copy left of a moved file, is never removed - a leftover may stay in rare cases.
- Ruling: an arrival is written down before the source of a move is removed - otherwise a crash between the two could take the arrived copy for a half-written one.
- Ruling: existing files are asked about again after Continue - the answer of before the interruption was given for the files of that moment.
- Ruling: transfers into or out of archives, to remote servers and those that Undo starts are not recorded - they have their own rules or belong to an entry of Undo - they end with Pathweft as before.
- Ruling: safe overwrite needs free space for the new file beside the old one; without it the copy fails and the old file stays.
- Ruling: with safe overwrite, a file that has other hard links is replaced under this name only; the other names keep the old contents.
- Ruling: Undo of a move's copy names its source, and moves the copy back when that source has gone since - Continue may have removed it after the entry was made, and the Recycle Bin would then hold the only copy.
- Ruling: a failed transfer whose card was not dismissed is offered again at the next start as Interrupted - it is just as unfinished.
- Ruling: a half-written file that somebody edited in place before Continue still counts as half-written - it keeps its file number - rare, and the source is there unchanged.
- Ruling: where the old file's own permissions cannot be given to the new one, the overwrite fails and the old file stays - a wider permission must not appear unasked.
- Ruling: the records are flushed to Windows, not to the disk - after a power cut the last lines may be missing, and those files are asked about like any existing file.

## Review focus

- A drive or share of an interrupted transfer that is not there at the next start: the start is not held up, and Continue says what is missing.
- A crash between the arrival of a moved file and the removal of its source.
- Another file put under the name of a half-written one before Continue.
- A folder copied beside itself ("name - Copy") and continued: one folder, not two.
- Two Pathwefts (ordinary and administrator) at once.
