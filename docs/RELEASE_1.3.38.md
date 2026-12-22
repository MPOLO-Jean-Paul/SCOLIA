# SCOLIA Pro natif 1.3.38

- Comptes enseignants : choix des fiches actives, recherche et création guidée.
- Encodage anonyme : confirmation explicite de l’enregistrement et de la remise, protection des modifications non enregistrées, contrôle des cotes manquantes.
- Secrétariat : réception des cotes par promotion, cours et période ; accès direct à la feuille et aux bulletins individuels ou collectifs, exports PDF et Excel.
- Recette avec comptes et apprenants fictifs sur serveur isolé ; aucune donnée réelle modifiée. Les résultats de CI et les artefacts signés sont à vérifier avant publication. Compatibilité du serveur central distinct et essais sur appareils physiques à confirmer.

## Continuité locale

- Le journal SQLite chiffré préexistant est conservé, avec clé d'idempotence stable. En cas de serveur silencieux, délai borné des écritures journalisées (3 s en LAN, 8 s par relais), puis reprise en arrière-plan ; les copies locales ne bloquent plus le thread de présentation.
- Rejeu périodique même lorsque le serveur est accessible mais n'a répondu que par un accusé provisoire ou une erreur temporaire. Vérification de l'identité de la session avant envoi. Les révocations de droits, l'expiration de session et les licences restent respectées.
- Les rubriques jamais téléchargées, les actions sensibles nécessitant le serveur et les documents officiels non mis en cache ne peuvent pas être garantis hors ligne. Le serveur central distinct doit être testé dans son propre environnement.
