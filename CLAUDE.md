# Murmur

Murmur ships as two apps from this one repo: the Mac app (`app/`, Swift) and the Windows app (`windows/`, C#). Keep them in sync.

## Mac and Windows stay in sync

When adding a new feature or changing behavior (text pipeline, chunking, cleanup, settings, UI, engines), implement it on both platforms in the same piece of work. If you change one, port it to the other, or say plainly why it can't be ported and what is left undone.

- Mirror behavior and defaults, not just the feature. Same setting names, same defaults, same user-visible text where the platform allows it.
- Note the port in the commit message, e.g. "Windows: ... (port of Mac a1cad4a)", as earlier commits do.
- Platform-only work (installer, permissions, menu bar vs tray, signing) is the exception.
- Before finishing, check `git log` for recent commits that touched only one platform and see if they still need porting.
