# Demo 00 · What data does the opened test patient have?

Open a test patient in Eclipse. Then start the file `PatientDataDiscovery.cs` from **Tools › Scripts**. An opened plan is optional for this example.

The **Patient Data Discovery** window counts the objects it finds. The coloured table rows show image series, structure sets, courses, plans and fields, among other things. The window shows up to 500 rows and shortens long UIDs. The CSV file contains all captured rows and the full UIDs. For series with more than five image objects, the script summarises the additional image objects while reading them. Use the button below the table to copy the file path.

The workshop version saves the CSV as `PatientDiscovery_<ID>_<timestamp>.csv` in the temporary folder of the current user. The file can contain names, birth dates, IDs and comments. Use a fictitious test case for the workshop. For suitable objects, the column `ExportBefehl` (export command) holds a movescu template. The script does not run these commands. The workshop copy uses fictitious DICOM addresses and AE titles.

On slide 15 you can switch between three excerpts of a fictitious output. Demo 01 in the folder `../01_HelloPlan` then shows how to display selected values of an opened plan.
