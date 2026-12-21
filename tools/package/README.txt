GMP Web
=======

GMP in your web browser: the same load screen, results, charts, tools and databases
as the GMP desktop program, running on your own computer. Free software from XquiziT Arms (GPL-3.0):
share it as you like.

Setting up (once)
-----------------
1. Unzip this folder anywhere, for example to your Desktop.
2. Nothing to copy: the database comes with GMP Web (see "The database" below).

Starting it
-----------
Double-click "Start GMP Web.cmd". A black window opens and your browser shows GMP Web at
http://localhost:5080/ . Keep the black window open while you work; close it to stop GMP Web.

If Windows says "Windows protected your PC", click "More info", then "Run anyway".
On a Mac or Linux, run start-gmp-web.sh instead (Ctrl+C stops it).

The database
------------
The database comes with GMP Web, in the Database folder beside GmpWeb.exe, as it comes with GMP.
Charlie keeps it up to date; each new version brings its newest copy. Keep the Database folder
with GMP Web. The powder pictures are John Perry's, who made them for Gordon's Reloading Tool and
gave them to the public domain. Never use them to identify an unknown powder.
Extras > Edit database works on a copy in your user data: it never changes the shipped one.
A database imported with an older version (Extras > Import from your DB, gone since 0.1.439) is
moved aside once, kept as "Database imported before 0.1.439" in your user data, and GMP Web says so.

Where things are kept
---------------------
- Your loads: Documents\GMP Web loads (File > Open and Save work in this folder; an older
  Documents\GRT-Web-UI loads is used while it's the only one). Copy .grtload files
  in or out with File > Upload / Download. To keep your loads somewhere else, choose
  File > Loads folder... and type the folder's full path; GMP Web uses it from its next start.
- Your own powders, bullets, calibers and guns: the same user database the GMP desktop program uses on
  this computer (not a portable GMP's UserData folder).
- GMP Web only listens on this computer (localhost). Nothing is put on the internet.

Options (add them after GmpWeb.exe in "Start GMP Web.cmd")
-----------------------------------------------------------
  --port 5081          another port, if 5080 is taken
  --loads "C:\path"    another folder for your loads (wins over File > Loads folder...)
  --db "C:\path\GordonsReloadingTool.db"   another database (a GordonsReloadingTool.db or a Database folder)

GMP Web is free software under the GNU General Public License v3.0 (LICENSE.txt, NOTICE.txt).
Gordon's Reloading Tool's database, help and wording belong to their rights holders.
