# SCOLIA Pro 1.3.43

- Présences : pointage du personnel dans l’application native, sans renvoi au navigateur ; administration depuis Configuration > Administrer les présences, avec mesure GPS récente, rayon réglable de 15 à 50 mètres, contrôle du compte central et confirmation par mot de passe. Appel des apprenants et registre du personnel adaptés aux petits écrans ; vérification de la promotion, de l’inscription, de la date et des doublons.
- Fluidité : démarrage plus court, suppression des attentes artificielles à la connexion, respect des réglages de réduction du mouvement, reprise de l’affichage lors du démarrage Android.
- Sécurité : limitation des données selon le rôle et les permissions dans les événements en direct, verrouillage des écritures par identité authentifiée et vérification des sessions révoquées.
- Enseignement : un cours ne peut être créé dans une promotion d’une autre année. Les cotes (y compris zéro), notes et remises de feuilles restent protégées contre l’archivage qui les écarterait des résultats.
- Finances : recherche du journal par code anonyme actif, nom, numéro de reçu et référence de transaction ; filtres locaux cohérents, distinction des reçus annulés, affichage mobile et export du code anonyme.
- Bulletins ITM/IEM : en-tête institutionnel officiel, cases de codes correctement remplies, distinction des identifiants administratifs et scolaires.

**Validation du candidat fonctionnel :** 1 660 tests automatisés, 34 parcours de bout en bout, 339 rendus d’interface sur six formats et six workflows réussis, avec données de démonstration. Les contrôles de GPS physique et de reprise réseau réelle restent à effectuer sur les appareils utilisateurs. La gestion des présences centrales nécessite la connexion au service central pour confirmer le pointage ; aucune position fictive n’est acceptée.

**Distribution :** conserver le même identifiant Android et le certificat historique. La publication exige le contrôle de compatibilité de mise à jour avec 1.3.42. Distribution Windows conditionnée à une signature Authenticode de confiance. Ne pas installer de paquet de validation au-dessus d’une version officielle.
