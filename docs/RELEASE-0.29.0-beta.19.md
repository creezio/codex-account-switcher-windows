# 0.29.0-beta.19 — Démarrage MCP et encodage du flux enfant

La mesure par étapes de la beta.18 a trouvé environ 11,5 secondes dans le
constructeur `RelayStore`, puis près de 10 secondes supplémentaires avant la
réponse de son enfant. Chaque processus réappliquait les ACL privées des mêmes
dossiers, même si elles étaient déjà conformes. Parent et enfant pouvaient ainsi
approcher le délai natif de 30 secondes avant le premier outil ; la saturation
mémoire constatée sur la machine aggravait ces délais.

`PrivateDirectory` compare désormais la protection, la forme canonique et les
règles d’accès exactes avant de réappliquer les ACL. Une permission supplémentaire,
une protection absente ou une ACL non conforme déclenche toujours la réparation
habituelle. Les propriétaires, groupes et SACL ne sont pas modifiés davantage
qu’avant. Les erreurs de lecture ne sont pas considérées comme une conformité.

Le flux du bootstrap vers son enfant utilise explicitement UTF-8 sans BOM,
comme les autres flux RPC du Switcher. La mesure de l’ancien flux indiquait
IBM850 : les arguments Unicode n’avaient donc pas un encodage MCP garanti.

Ces changements utilisent un nouveau parent immuable `bootstrap/multiplex-v3`.
Les contrôles de compte, de cible, d’empreinte, de version et de permission
restent actifs. Les diagnostics asynchrones et le transport de grandes requêtes
de la beta.18 sont conservés. Les clients locaux doivent lire le chemin actuel
de leur plugin ; ceux qui valident les chemins explicitement doivent reconnaître
v3 à partir de la beta.19.

La reprise native de chaque chat existant exige un appel `get_setup` par la
surface d’outils du modèle, puis la relecture de son partage et des réservations.
Une réussite du helper stdio seul reste une preuve de transport, sans démontrer
que Codex a rechargé le catalogue du modèle. Aucune écriture incertaine ne doit
être rejouée sous un nouvel identifiant.
