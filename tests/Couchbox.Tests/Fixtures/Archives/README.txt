Tiny .7z test fixtures for GameArchiveTests. The content is generated filler bytes
(512 bytes, byte i = (i*seed+7) mod 251), NOT games. The .zip fixtures are built in code by the tests.

7z cannot be written by .NET or SharpCompress, so these were made with the 7z command line
(p7zip). Seeds: Test Game.nes 3, Solid Game.nes 5, First Game.sfc 7, Second Game.sfc 11,
Sub Game.sfc 13, Secret Game.nes 17. readme.txt is one line of text.

  cd one   && 7z a -mx=9 -ms=off one-game.7z "Test Game.nes"
  cd solid && 7z a -mx=9 -ms=on  solid-with-readme.7z "Solid Game.nes" readme.txt
  cd multi && 7z a -mx=9 two-games.7z "First Game.sfc" "Second Game.sfc"
  cd sub   && 7z a -mx=9 in-folder.7z "Sub Game"          (holds Sub Game/Sub Game.sfc)
  cd enc   && 7z a -mx=9 -ppassword -mhe=on encrypted-header.7z "Secret Game.nes"

The password of encrypted-header.7z is "password" (headers are encrypted too, so even the list of
names is locked: the launcher must treat it as unreadable).
