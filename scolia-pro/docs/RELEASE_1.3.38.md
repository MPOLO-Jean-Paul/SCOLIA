# SCOLIA Pro 1.3.38

- Comptes enseignants : sélection et recherche des fiches actives, création guidée et formulaires adaptatifs.
- Encodage anonyme : distinction entre note locale, note enregistrée et feuille remise ; contrôle des cotes manquantes et des modifications non enregistrées.
- Secrétariat : réception par promotion, cours et période, ouverture directe des feuilles, bulletins individuels ou collectifs et exports PDF/Excel.
- Continuité hors ligne : conservation des écritures dans le journal SQLite chiffré, délais d’attente limités en cas de serveur silencieux, retransmission automatique au retour du réseau avec la même clé d’idempotence ; reprise également après un accusé provisoire et contrôle de l’identité du compte.

**Validation.** Les six workflows du candidat et 1 585 tests automatisés ont réussi, dont les tests de transmission des notes avec comptes et apprenants fictifs. Android 16 a été vérifié sur émulateur. Les essais prolongés sur appareils physiques et la compatibilité avec le serveur central distinct restent à confirmer.

**Limites.** Les ressources jamais téléchargées, les opérations nécessitant le serveur et les documents officiels non mis en cache ne sont pas garantis hors ligne. Les données transmises à la boîte cloud restent en attente de confirmation métier ; droits, révocation et expiration de session restent respectés.
