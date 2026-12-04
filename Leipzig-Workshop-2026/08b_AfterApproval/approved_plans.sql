-- 08b_AfterApproval – zweiter Weg zum Auslöser: Planungsfreigaben aus der ARIA-Datenbank lesen (nur SELECT).
-- Für einen Dienst, der ohne geöffnetes Eclipse regelmäßig nachsieht. Das ESAPI-Skript AfterApproval.cs nutzt
-- stattdessen PlanSetup.ApprovalHistory.
--
-- Schema und Statuswerte am 19.11.2026 lesend geprüft (ARIA-Datenbank, Eclipse/ARIA 18; nur Spaltennamen und Statuswerte):
--   dbo.PlanSetup.Status       'Unapproved', 'Reviewed', 'PlanApproval', 'TreatApproval', 'ExternalApproval',
--                              'Rejected', 'Retired', 'CompletedEarly', 'Completed'
--   dbo.PlanSetup.StatusDate   Zeitpunkt des aktuellen Status, StatusUserName = wer
--   dbo.Approval               Verlauf: ApprovalType = 'PlanSetup', TypeSer = PlanSetup.PlanSetupSer, Status, StatusDate
--   dbo.RTPlan.PlanUID         DICOM-UID des Plans (Teil des idempotenten Schlüssels)
-- In anderen Häusern und Versionen vorher selbst prüfen. Nicht dokumentierte Datenbank – Varian kann sie ändern.
--
-- Idempotenter Schlüssel je Ereignis: PlanUID + Zeitpunkt der Planungsfreigabe. Ein Dienst merkt sich erledigte
-- Schlüssel (Journal) und liest mit @Since nur ein Zeitfenster; doppelte Treffer erzeugen so keine Doppelaufträge.

DECLARE @Since datetime = DATEADD(day, -1, GETDATE());

SELECT  c.CourseId,
        ps.PlanSetupId,
        rp.PlanUID,
        a.StatusDate         AS PlanningApprovedAt,
        ps.Status            AS CurrentStatus
FROM    dbo.Approval  a
JOIN    dbo.PlanSetup ps ON ps.PlanSetupSer = a.TypeSer
JOIN    dbo.Course    c  ON c.CourseSer     = ps.CourseSer
JOIN    dbo.RTPlan    rp ON rp.PlanSetupSer = ps.PlanSetupSer
WHERE   a.ApprovalType = 'PlanSetup'
  AND   a.Status       = 'PlanApproval'
  AND   a.StatusDate  >= @Since
  AND   ps.Status NOT IN ('Unapproved', 'Rejected', 'Retired')   -- inzwischen zurückgenommen: kein Auslöser
ORDER BY a.StatusDate;
-- Patientenbezug (dbo.Course.PatientSer → dbo.Patient) bewusst weggelassen: Für die Jobliste reichen Plan und UID.
-- Ein echter Dienst braucht ihn für Ablage und Termin – dann nur im geschützten Dienst, nie in Logs.
