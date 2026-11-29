## Related issue(s)

(Required; list one issue per line using the formats below)

- fixes #N    ← closes automatically when merged
- fixes #N    ← same as above (list multiple issues on separate lines; **do not use the placeholder `fixes #N`** — GitHub only recognizes literal numbers)
- Related #N  ← deferred issue that must remain open (**do not use fixes/closes**, or it will be closed accidentally)
- If no issue exists, create one first — asynchronous workflow

⚠️ Self-check: does every `fixes #N` in the commits appear above? Are deferred issues guaranteed to have no closing keywords?

## Summary

(What changed and why; list behavior changes separately)

⚠️ **After pushing new commits to this PR branch, return here and update the summary** — stale text prevents reviewers from seeing the full scope

## Self-check

- [ ] New logic has corresponding tests (`dotnet test SideDesk.slnx -c Debug` all green)
- [ ] User-visible text follows the i18n workflow (keymap → gen-dicts → translations, check-i18n exit 0)
- [ ] Logging uses RuntimeLog (no new bare `Debug.WriteLine`)
- [ ] Documentation for behavior changes is updated (the relevant `docs/` pages; Chinese topic docs/ADRs have matching English versions under `docs/en/`)
- [ ] If this PR had red CI: attribution follows `docs/workflow.md` "CI failure handling", and an attribution reply is posted on this PR (same cause → append to the existing issue; new cause → file a new issue; both must name the issue number)
- [ ] Auto-fix monitoring is enabled for this PR (Claude Code desktop app: `ccd_pr` `set_monitor`; see "After opening a PR" in `docs/workflow.md`)
- [ ] CI is all green (unit tests / Release / international build / zero-tolerance i18n)

## Review notes for maintainers

- Requesting changes is normal: rework continues on the **original branch**, and this PR stays open
- Full workflow: `docs/workflow.md`
