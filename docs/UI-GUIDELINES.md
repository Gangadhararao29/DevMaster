# DevMaster — UI & Design Guidelines

## Visual Principles

- **Native Fluent Shell**: Built on `WPF-UI` (`Wpf.Ui.Controls`) with neutral surfaces, crisp 1px subtle dividers, and one primary accent color for active navigation, selection, and primary actions.
- **Semantic Status Colors**:
  - Success / Verified / Ready: Green (`#15803D` light / `#4ADE80` dark)
  - Warning / Outdated / Degraded / Conflict: Amber (`#B45309` light / `#FBBF24` dark)
  - Error / Failed / Security Critical / Production Banner: Red (`#B91C1C` light / `#F87171` dark)
  - Secondary metadata: Muted slate/grey
- **Typography Scale** (WPF device-independent units):
  - Page title: 24–26 DIP (`SemiBold`)
  - Section heading: 16–18 DIP (`SemiBold`)
  - Body / DataGrid text: 13–14 DIP
  - Metadata / Badges / Monospace paths: 11–12 DIP
- **Density & Anti-Patterns**:
  - Avoid oversized empty cards, nested borders, gradients, or decorative animations.
  - Use compact DataGrids with detail panels, split panels for master/detail (Active Runs, Project Workspace, System Doctor), and tabs for dense diagnostics (Project Doctor, Project Editor).
  - Never use modal dialogs for non-blocking status messages; use the shell notification bar / InfoBar.
  - Reserve modal dialogs for destructive confirmation, production warnings, command approval, IDE fallback selection, and `Ctrl+K` Command Palette.
  - Support both Light and Dark themes and Windows 10 (build 19044+) & Windows 11 without relying on Windows 11-only Mica/Acrylic effects.
