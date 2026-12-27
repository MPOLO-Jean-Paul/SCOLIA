# SCOLIA Pro 1.3.29 — Android

- Pour les établissements ayant activé le catalogue central, le téléphone reprend les modifications des sections et du calendrier dès qu’Android permet la synchronisation. Une coupure conserve les saisies en attente dans la copie locale. L’arrêt du serveur historique ne repousse plus le prochain cycle central après une synchronisation réussie.
- Le catalogue et la file de saisies sont rattachés au compte et à l’établissement. Un refus d’accès reçu du service central retire les anciennes copies de la consultation. Les saisies en conflit restent disponibles pour correction par un compte autorisé.
- Les sections, années, périodes et promotions peuvent être consultées hors connexion après une première synchronisation. La modification des sections et la création d’années restent provisoires jusqu’à confirmation du service central.

Le raccordement du service Vercel–Turso est une opération distincte de la mise à jour de l’application. Les établissements utilisant le serveur existant gardent leur configuration. Les dossiers d’apprenants, inscriptions et paiements continuent d’utiliser leur circuit habituel.

L’APK de mise à jour est accompagné de son empreinte SHA-256.
