# 0.29.0-beta.17 — Stabilisation du cache du relais

Le contrôle d’intégrité du plugin utilise désormais le même chemin de bootstrap
que son préparateur, `bootstrap/multiplex-v1/CreezioRelay.exe`. Il ne provoque plus
une réinstallation du cache courant simplement parce que le bootstrap historique
était situé dans son dossier parent. Les clients peuvent conserver une configuration
lue en mémoire pendant leur opération.

Les capacités de la beta.16 restent inchangées : appels directs concurrents,
idempotence durable, arguments JSON de 8 Mio, trames de 16 Mio et contrôle UTF-8.
Le nouveau test accepte plusieurs contrôles successifs du même cache sans modifier
ses octets ou sa version, et refuse l’ancien chemin avant sa migration.

La régularisation réelle de la PR Certivan #7 est confirmée : commit déclaré une
fois et travail `submitted`, version 5, génération 1. La V5 d’architecture est
également enregistrée et relue : 68 pages, annexe incluse et empreintes conformes,
sans doublon. Ces opérations ont été effectuées par leurs chats propriétaires avec
leurs propres bindings. Le checkout du contributeur est préservé.
