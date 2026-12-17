CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
    "ProductVersion" TEXT NOT NULL
);

BEGIN TRANSACTION;
CREATE TABLE "Logins" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Logins" PRIMARY KEY AUTOINCREMENT,
    "EventId" TEXT NOT NULL,
    "AgentId" TEXT NOT NULL,
    "AgentName" TEXT NULL,
    "Email" TEXT NULL,
    "IpAddress" TEXT NULL,
    "Country" TEXT NULL,
    "Region" TEXT NULL,
    "City" TEXT NULL,
    "Latitude" REAL NULL,
    "Longitude" REAL NULL,
    "LoginDateTime" TEXT NOT NULL,
    "CreatedAt" TEXT NOT NULL
);

CREATE INDEX "IX_Logins_AgentId_LoginDateTime" ON "Logins" ("AgentId", "LoginDateTime");

CREATE UNIQUE INDEX "IX_Logins_EventId" ON "Logins" ("EventId");

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261216135407_InitialCreate', '10.0.16');

COMMIT;

BEGIN TRANSACTION;
CREATE TABLE "Agents" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Agents" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "Email" TEXT NULL
);

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261217173129_AddMonitoredAgents', '10.0.16');

COMMIT;

