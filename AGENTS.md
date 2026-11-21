# Readable, shared code

Treat code as writing for its next reader. Prefer clear names, small cohesive methods, and comments that explain intent. Reuse existing Pachyderm controls and library algorithms. Keep shared definitions in their owning libraries rather than maintaining parallel copies in each application.

A request to reference existing code does not authorize changing that library. Keep desktop presentation choices local unless a shared-library change is explicitly requested. Preserve Rhino host assembly versions and keep standalone build outputs separate from host build outputs.
