# SCOLIA Pro Client — recette MSIX 1.3.45.0

Candidat indépendant du tag Android 1.3.45 : base officielle exacte 9edfe6017951cf899b0e33fac2f9c883d19580ca, mécanisme client Store complet repris du candidat 1.3.44.0 (#315). Le changement de chemin Preferences.cs est combiné avec les finitions Android existantes. Aucun changement de version ni de distribution Android.

Windows CI construit des packages de validation avec une identité distincte et un certificat éphémère, teste installation, accès serveur de démonstration et mise à niveau, puis construit uniquement un MSIX x64 destiné à Partner Center avec l'identité existante JP-Services.SCOLIAPro. Le paquet est un candidat, non signé pour distribution directe ; aucun appel Microsoft, aucun secret, aucun déploiement et aucune soumission. La soumission manuelle 1.3.44.0 reste distincte. Une approbation Windows et une vérification de la soumission existante sont nécessaires avant toute nouvelle mise à jour. Ne pas modifier le tag Android.
