# Agent Login Monitor — Genesys Cloud

Application web qui affiche le **dernier lieu de connexion (approximatif)** des agents d'un centre de contact
Genesys Cloud. Elle écoute en temps réel les notifications d'authentification, extrait l'adresse IP,
la géolocalise et met à jour un tableau de bord.

| Élément | Technologie |
|---|---|
| Backend | C# / ASP.NET Core (.NET 10), Minimal API |
| Authentification Genesys | OAuth 2.0 Client Credentials |
| Notifications Genesys | WebSocket (`ClientWebSocket`) |
| Mises à jour du navigateur | SignalR |
| Base de données | SQLite + Entity Framework Core (migrations) |
| Géolocalisation | [ipapi.co](https://ipapi.co) (HTTPS, sans clé) |
| Frontend | HTML + JavaScript (pages statiques servies par ASP.NET Core) |
| Tests | xUnit |

> Ce projet a été réalisé avec l'assistance d'une IA (Claude, d'Anthropic), utilisée étape par étape pour le développement.

---

## 1. Architecture

```mermaid
flowchart LR
    subgraph Genesys["Genesys Cloud"]
        OAUTH["login.{region}<br/>/oauth/token"]
        REST["api.{region}<br/>/api/v2/users<br/>/api/v2/notifications/channels"]
        WS["WebSocket<br/>(connectUri du canal)"]
    end

    subgraph App["AgentLoginMonitor (ASP.NET Core)"]
        TP["TokenProvider<br/>jeton en cache + renouvellement"]
        UC["UsersClient<br/>utilisateurs + pagination + recherche"]
        MON["Monitor<br/>(BackgroundService)<br/>canal, abonnements, reconnexion"]
        NC["NotificationClient<br/>écoute + ProcessAsync"]
        EP["EventParser<br/>filtre les connexions réussies"]
        GEO["GeoLocator<br/>IpClassifier + cache + quota"]
        DB[("SQLite<br/>Logins, Agents")]
        HUB["DashboardHub<br/>(SignalR)"]
        API["API /api/*<br/>+ connexion admin"]
    end

    IPAPI["ipapi.co"]
    UI["Navigateur<br/>tableau de bord, agents,<br/>historique, simulateur"]

    TP --> OAUTH
    UC --> REST
    MON --> REST
    NC <--> WS
    MON --> NC
    NC --> EP
    NC --> GEO --> IPAPI
    NC --> DB
    NC --> HUB
    API -- simulateur --> NC
    API --> DB
    UI -- HTTPS + cookie --> API
    HUB -- "LoginSaved / StatusChanged" --> UI
```

### Parcours d'une connexion d'agent

1. Au démarrage, le `Monitor` **crée un canal** (`POST /api/v2/notifications/channels`) et reçoit son `connectUri`.
2. Il **abonne** le canal au sujet `v2.audits.entitytype.AuthUser.entityid.{userId}` de chaque agent surveillé
   (`PUT …/subscriptions`). Il n'y a **qu'une seule WebSocket** pour tous les agents.
3. Un agent se connecte à Genesys, qui envoie un message `{ topicName, eventBody }` sur la WebSocket.
4. `EventParser` garde seulement `action = "Authenticate"` **et** `message.localizableMessageCode = "USER_AUTH_SUCCESS"`,
   et ignore les heartbeats et les autres événements.
5. L'IP est choisie dans `remoteIp` (la première IP publique), puis **géolocalisée**.
6. La connexion est **enregistrée**. L'`EventId` est unique, donc un même événement reçu deux fois n'est gardé qu'une fois.
7. SignalR prévient les navigateurs, et le tableau de bord se met à jour **sans recharger la page**.

---

## 2. Installation

**Prérequis :** [.NET SDK 10](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/Estcepoire/genesys.git
cd genesys
dotnet tool restore          # installe dotnet-ef (outil local)
dotnet restore
dotnet dev-certs https       # certificat HTTPS de développement
```

## 3. Configuration

Aucun identifiant n'est écrit dans le code. Les valeurs de `appsettings.json` sont **vides**. Le modèle
complet est dans [`AgentLoginMonitor/appsettings.Example.json`](AgentLoginMonitor/appsettings.Example.json).

| Clé | Rôle | Exemple |
|---|---|---|
| `Genesys:Region` | domaine de la région Genesys | `euw2.pure.cloud` (Londres) |
| `Genesys:ClientId` | Client ID OAuth (Client Credentials) | — |
| `Genesys:ClientSecret` | Client Secret OAuth | — |
| `Admin:Username` | identifiant de l'administrateur du tableau de bord | `admin` |
| `Admin:Password` | mot de passe de l'administrateur | — |

**En développement**, utilisez les *user-secrets* : les valeurs restent hors du dépôt.

```bash
cd AgentLoginMonitor
dotnet user-secrets set "Admin:Username" "admin"
dotnet user-secrets set "Admin:Password" "<mot de passe fort>"
dotnet user-secrets set "Genesys:ClientId" "<client id>"
dotnet user-secrets set "Genesys:ClientSecret" "<client secret>"
```

**En production**, utilisez des variables d'environnement : `Genesys__ClientId`, `Genesys__ClientSecret`,
`Admin__Password`, etc.

> **Mode démo :** sans `ClientId` ni `ClientSecret`, l'application démarre avec un **faux Genesys**
> (`FakeGenesys` + `FakeWebSocketServer`). Il fournit 7 utilisateurs de test, des connexions aléatoires
> et une coupure volontaire toutes les 30 s pour montrer la reconnexion.

Le client OAuth Genesys doit avoir les permissions de **lecture des utilisateurs** et des **audits**.
Sinon, l'API répond `403`.

## 4. Base de données

La base SQLite (`logins.db`) est **créée et mise à jour automatiquement** au démarrage (`Database.MigrateAsync`).

- Migrations EF Core : [`AgentLoginMonitor/Migrations/`](AgentLoginMonitor/Migrations)
- Script SQL équivalent : [`database.sql`](database.sql)

| Table | Contenu |
|---|---|
| `Logins` | l'historique : EventId (unique), AgentId, AgentName, Email, IpAddress, Country, Region, City, Latitude, Longitude, LoginDateTime, CreatedAt |
| `Agents` | les agents choisis pour être surveillés |

Pour régénérer le script après une modification du modèle :

```bash
cd AgentLoginMonitor
dotnet ef migrations add <NomDeLaMigration>
dotnet ef migrations script -o ../database.sql
```

## 5. Lancement

```bash
cd AgentLoginMonitor
dotnet run --launch-profile https
```

Ouvrez **https://localhost:7080** et connectez-vous avec le compte administrateur configuré.

| Page | Rôle |
|---|---|
| Tableau de bord | agents surveillés, localisations détectées, état de la connexion, dernière connexion de chaque agent (en temps réel) |
| Agents | recherche et pagination des utilisateurs Genesys, sélection multiple des agents à surveiller |
| Historique | connexions passées filtrées par agent, nom, pays et dates, de la plus récente à la plus ancienne |
| Simulateur | injecte une notification dans le même circuit que la WebSocket, sans connexion Genesys réelle |

## 6. Tests

```bash
dotnet test
```

28 tests automatisés couvrent les scénarios de la section 7 de l'énoncé :

| # | Scénario | Résultat attendu | Test |
|---|---|---|---|
| 1 | Connexion réussie | lieu affiché | `Scenario1_connexion_reussie` |
| 2 | Connexion depuis une autre IP | dernier lieu mis à jour, historique conservé | `Scenario2_connexion_depuis_une_autre_ip` |
| 3 | Plusieurs agents | chaque connexion associée au bon agent | `Scenario3_plusieurs_agents` |
| 4 | Même événement reçu deux fois | doublon refusé | `Scenario4_doublon` |
| 5 | IP manquante | lieu inconnu | `Scenario5_ip_manquante_ou_inutilisable` |
| 6 | Géolocalisation en panne | l'application continue | `Scenario6_geolocalisation_en_panne` |
| 7 | WebSocket coupée | reconnexion | `Scenario7_websocket_silencieuse_detectee` |
| 8 | Jeton expiré | nouveau jeton obtenu | `Scenario8_jeton_expire_renouvele` |
| 9 | Événement non lié | ignoré | `Scenario9_evenement_non_lie_ignore` (et variantes) |
| 10 | Redémarrage | historique toujours disponible | `Scenario10_historique_garde_apres_redemarrage` |

Les mêmes scénarios peuvent être joués à la main depuis la page **Simulateur**.

## 7. Gestion des erreurs

| Situation | Réaction |
|---|---|
| Jeton expiré ou refusé (401) | jeton renouvelé 60 s avant expiration ; sur un 401, jeton neuf puis nouvel essai |
| WebSocket coupée, ou aucun heartbeat depuis 90 s | reconnexion avec attente exponentielle (2 s, 4 s, 8 s… jusqu'à 1 min) |
| `v2.system.socket_closing` | reconnexion immédiate |
| Canal proche de son expiration (24 h) | nouveau canal au bout de 23 h |
| Échec d'abonnement, erreur de l'API Genesys | reconnexion complète |
| JSON invalide, propriétés manquantes | message rejeté et journalisé, l'écoute continue |
| IP manquante, invalide, privée ou multiple | lieu inconnu ; si plusieurs IP, la première publique est gardée |
| Géolocalisation indisponible ou trop lente (5 s) | lieu inconnu, la connexion est quand même enregistrée |
| Quota de géolocalisation dépassé (429) | pause de 15 min, avec cache des IP déjà vues |
| Erreur de base de données | journalisée, l'écoute continue |

Les journaux ne contiennent jamais les identifiants. En cas d'échec OAuth, seul le code HTTP est écrit.

## 8. Sécurité

- Le Client Secret reste **côté serveur**. Il n'est jamais envoyé au navigateur.
- Aucun identifiant dans le code : user-secrets ou variables d'environnement.
- Communications externes en **HTTPS / WSS**. L'application elle-même force HTTPS.
- Pages, API et SignalR accessibles **seulement après connexion**. Le cookie est `HttpOnly`, `Secure` et `SameSite=Strict`.
- Connexion limitée à **5 essais par minute**, avec un mot de passe comparé à durée constante.
- Les textes venant de Genesys sont échappés avant affichage (protection XSS).

## 9. Limites et pistes d'amélioration

- La géolocalisation d'une IP est **approximative** : elle peut donner le lieu d'un VPN, d'un proxy ou du fournisseur d'accès.
- Un seul compte administrateur, défini dans la configuration. On pourrait passer à ASP.NET Identity ou à un SSO.
- Un canal Genesys accepte au plus 1 000 abonnements. Au-delà, il faudrait plusieurs canaux.
- En production : SQL Server (il suffit de changer le fournisseur EF Core) et un service de géolocalisation payant (MaxMind, ipinfo).
- Développement et tests réalisés avec le faux Genesys, en attendant les identifiants de l'environnement de test.
