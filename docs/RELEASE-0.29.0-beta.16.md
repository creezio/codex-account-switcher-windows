# 0.29.0-beta.16 — Concurrence MCP et médias Certivan

Les conversations partagent un moteur dédié aux outils, avec plusieurs requêtes
en vol et des réponses corrélées par identifiant. Le verrou par propriétaire
qui refusait les appels concurrents est supprimé. Les opérations portant le même
identifiant attendent un reçu unique ; les écritures `executing` ou `uncertain`
ne sont jamais renvoyées automatiquement. Une annulation ne ferme pas le moteur
des autres appelants. Le démarrage et le renouvellement d’authentification sont
coordonnés séparément des appels métier.

Le Switcher ou un worker extérieur aux moteurs natifs démarre le broker. Cela
évite que la fermeture d’une conversation ou de son bureau coupe le moteur partagé.
Le nouveau parent MCP est publié dans un chemin `bootstrap/multiplex-v1` distinct :
aucun parent historique encore actif n’est réécrit. Les anciens parents peuvent
charger le nouvel enfant ; le multiplexage du parent est activé à la reconnexion
native de leur connexion.

Les arguments acceptent 8 Mio UTF-8 et les enveloppes de requête 16 Mio. Les
plafonds des réponses et les permissions restent inchangés. `get_setup` expose ces
capacités. Un client local conservant les anciennes limites de 200000/262144
continuera à refuser les documents avant de contacter le relais.

Le code Certivan a été relu sur `origin/main` au commit
`9ef91a1755536a9e2a0351cc14d82bb76091c23c`, sans changer le checkout de contribution
`88f29c61ac091ead2f2f8e3f87fbbeba89264e75`. Les contrats utilisent toujours le base64
complet pour les PDF et les images de 4 Mio au maximum. R2 intervient après l’import
des images. Aucun nouveau protocole de stockage, lien public ou droit R2 n’est ajouté.

La recette native initiale a confirmé quatre lectures `roadmap_list_work` envoyées
en parallèle, quatre résultats métier valides, un broker et un seul app-server
propriétaire. Aucun document, média ou réservation n’a été modifié par cette recette.
Les régressions couvrent également quarante appels par IPC Windows, les réponses
hors ordre, les annulations, les reprises après crash, le renouvellement d’identité,
les bornes des contenus et les caractères UTF-8. Les tests de gros documents
utilisent un fournisseur fictif ; ils ne prétendent pas publier la V5 ni les images.
