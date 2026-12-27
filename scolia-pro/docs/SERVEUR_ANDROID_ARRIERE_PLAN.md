# Serveur Android : continuité après fermeture de l'interface

Le téléphone configuré volontairement comme serveur héberge SCOLIA via un service Android au premier plan de type `connectedDevice`. L'API ne doit pas démarrer en dehors de ce service ; la notification indique un diagnostic, distinct du test de santé de l'API. La simple réduction de la fenêtre, le verrouillage et le retrait de la tâche ne sont pas un arrêt explicite.

## Réglages indispensables et limites

- Laisser le téléphone alimenté et sur le réseau privé de l'établissement.
- Dans les informations de l'application SCOLIA, autoriser l'activité batterie en arrière-plan (« Sans restriction » si proposé) et les notifications. Sur TECNO/Infinix/itel, vérifier aussi la gestion du démarrage automatique / Phone Master selon le modèle. Les intitulés peuvent varier.
- Android 34+ : le verrou Wi-Fi FullLowLatency ne protège pas le réseau lorsque l'écran est éteint ou l'application n'est pas au premier plan. Le service de premier plan et le verrou CPU ne garantissent pas à eux seuls l'accès réseau pendant Doze ; l'exemption batterie est un choix de l'utilisateur.
- L'arrêt forcé d'Android, le bouton Arrêter des services actifs, une coupure d'alimentation, le blocage de l'application par le constructeur ou la perte du réseau peuvent rendre l'API inaccessible. Ne pas contourner ces décisions ; ouvrir à nouveau SCOLIA pour reprendre. La reprise automatique après redémarrage reste soumise aux autorisations du système.

## Recette

Le test Android 16 crée un serveur de démonstration via l'interface dans le package isolé, simule l'autorisation batterie sur cet émulateur, vérifie le service au premier plan et requête l'API réelle depuis le runner via ADB avant/après Home, écran éteint, retrait de tâche puis arrêt forcé. Ce test n'est pas une preuve du Wi-Fi physique ni de la politique batterie TECNO.

Pour une recette terrain : sur le téléphone serveur et un autre appareil connecté, tester la lecture et une opération synthétique avec écran visible, Home, verrouillage de plusieurs minutes, retrait des récents, puis restauration après une coupure Wi-Fi. Vérifier la notification et Poste et réseau. Ne pas utiliser de vrais dossiers pour la recette.

Sources officielles :
- https://developer.android.com/training/monitoring-device-state/doze-standby
- https://developer.android.com/reference/android/net/wifi/WifiManager
- https://developer.android.com/develop/background-work/services/fgs/handle-user-stopping
