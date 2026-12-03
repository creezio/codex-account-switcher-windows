# 0.29.0-beta.12 — Détection des instances

La vérification de l’identité des processus utilise désormais les droits Windows
de consultation limitée et compare l’heure de création avant de vérifier si le
processus est toujours actif. Un numéro réattribué à un service Windows protégé
ne laisse plus une ancienne instance bloquée sur « État à vérifier » lorsque son
identité différente peut être établie.

Si le service refuse même la consultation limitée, un inventaire système borné
permet de vérifier son heure de création sans ouvrir ce processus. L’inventaire
est validé contre le processus courant avant de servir à écarter une identité
périmée. Un inventaire invalide ou une identité correspondante reste bloquant.

L’identité et l’état actif sont vérifiés sur le même handle Windows. Si Windows
refuse réellement de vérifier une identité correspondante, les actions restent
bloquées pour éviter un double lancement ou une fermeture du mauvais processus.
Cette correction s’applique à toutes les instances et aux autres vérifications
de processus du Switcher. Elle ne modifie ni les comptes ni les conversations.
