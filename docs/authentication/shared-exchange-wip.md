# Identity #25 checkpoint (24 December 2026 NZDT)

This non-release tag preserves documentation development only; do not infer a
live deployment or shared-server acceptance. The standalone Identity runtime
and package pins are intentionally unchanged. The parent commit contains
canonical documentation with verified shared framework 5.0.120 release and
real local Portal against existing TEST; it awaits the Invoicing #109 actual
shared-service deployment and repeat Portal browser proof.

Resume normal feature branch from this checkpoint's parent. Confirm the final
merged Invoicing/Portal PR and corresponding candidate/trusted TEST, production
read-only, package publication and local browser evidence; update canonical
README/rollout proof (especially distinguish historical duplicate vs current
shared installation). Only then push the feature branch, because Identity
push/PR deployment to TEST would unnecessarily interfere with current
Invoicing/Portal testing. The normal reviewed docs PR and its standard
deployment/checks complete #25; no issuer runtime code or configuration changes,
production fixture sends, account mutations, or new Portal hosting are in scope.
