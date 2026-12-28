{ UPDATE-06: every file the update replaces or removes is first renamed aside, to "<name>.<time>.old". Windows allows
  that for a program or library in use, so nothing has to be closed and no copy waits for a lock. When the update
  succeeds the renamed copies are deleted (one still loaded, at the next restart). When it fails, setup's own rollback
  has deleted the new files and the renamed ones get their names back: the old version is whole again. }
var
  AsideNames, AsideCopies, RemovedNames: TStringList;
  FilesInstalled: Boolean;
  IndexStopped, NetworkStopped, HardwareStopped: Boolean;

function AsideName(const Path: String): String;
begin
  Result := Path + '.' + GetDateTimeString('yyyymmddhhnnss', #0, #0) + '.old';
  while FileExists(Result) do begin
    Sleep(100);
    Result := Path + '.' + GetDateTimeString('yyyymmddhhnnss', #0, #0) + '.old';
  end;
end;

function IsAsideName(const Name: String): Boolean;
var
  Start, I: Integer;
begin
  Result := False;
  Start := Length(Name) - 18; { the point, 14 digits and ".old" }
  if Start < 2 then Exit;
  if CompareText(Copy(Name, Length(Name) - 3, 4), '.old') <> 0 then Exit;
  if Copy(Name, Start, 1) <> '.' then Exit;
  for I := Start + 1 to Start + 14 do
    if Pos(Copy(Name, I, 1), '0123456789') = 0 then Exit;
  Result := True;
end;

{ The new name, or '' when there was no file or it could not be renamed (setup then replaces it in place, as before). }
function SetAside(const Path: String): String;
var
  Copied: String;
begin
  Result := '';
  if not FileExists(Path) then Exit;
  Copied := AsideName(Path);
  if not RenameFile(Path, Copied) then begin
    Log('Could not be set aside, so it is replaced in place: ' + Path);
    Exit;
  end;
  if AsideNames = nil then begin
    AsideNames := TStringList.Create;
    AsideCopies := TStringList.Create;
  end;
  AsideNames.Add(Path);
  AsideCopies.Add(Copied);
  Result := Copied;
end;

procedure SetFileAside;
begin
  SetAside(ExpandConstant(CurrentFileName));
end;

{ For the files a light update removes; the path is relative to the application folder. }
procedure SetRemovedAside(const Path: String);
begin
  if RemovedNames = nil then RemovedNames := TStringList.Create;
  RemovedNames.Add(ExpandConstant('{app}\') + Path);
  SetAside(ExpandConstant('{app}\') + Path);
end;

{ SHELL-06: delete a file, or, while a program still has it loaded, rename it aside and delete it at the next restart. }
procedure RetireFile(const Path: String);
var
  Aside: String;
begin
  if not FileExists(Path) then Exit;
  if DeleteFile(Path) then Exit;
  if CompareText(ExtractFileExt(Path), '.old') = 0 then
    Aside := Path
  else begin
    Aside := AsideName(Path);
    if not RenameFile(Path, Aside) then begin
      Log('The file in use could not be moved aside: ' + Path);
      Exit;
    end;
  end;
  Log('Still in use, deleted at the next restart: ' + Aside);
  if IsAdmin() then RestartReplace(Aside, '');
end;

{ Deletes the copies set aside by this update and any an earlier one had to leave. }
procedure DeleteAside(const Directory: String; Retire: Boolean);
var
  Found: TFindRec;
  Path: String;
begin
  if FindFirst(AddBackslash(Directory) + '*', Found) then
    try
      repeat
        Path := AddBackslash(Directory) + Found.Name;
        if (Found.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then begin
          if (Found.Name <> '.') and (Found.Name <> '..') and ((Found.Attributes and FILE_ATTRIBUTE_REPARSE_POINT) = 0) then
            DeleteAside(Path, Retire);
        end else if IsAsideName(Found.Name) then begin
          if Retire then RetireFile(Path) else DeleteFile(Path);
        end;
      until not FindNext(Found);
    finally
      FindClose(Found);
    end;
end;

{ A file whose new one was not written (Ignore in a setup run by hand) keeps the old one. }
procedure KeepUnreplaced;
var
  I: Integer;
begin
  if AsideNames = nil then Exit;
  for I := 0 to AsideNames.Count - 1 do begin
    if FileExists(AsideNames[I]) or not FileExists(AsideCopies[I]) then Continue;
    if (RemovedNames <> nil) and (RemovedNames.IndexOf(AsideNames[I]) >= 0) then Continue;
    if RenameFile(AsideCopies[I], AsideNames[I]) then Log('Not replaced, so the previous file stays: ' + AsideNames[I]);
  end;
end;

{ Removes the copies set aside and the per-version shell handlers of earlier releases. }
procedure RetireOldFiles;
var
  Found: TFindRec;
  Directory: String;
begin
  KeepUnreplaced;
  Directory := ExpandConstant('{app}');
  Log('Removing the replaced files from ' + Directory);
  DeleteAside(Directory, True);
  if FindFirst(Directory + '\PathweftShell-*', Found) then
    try
      repeat
        if (CompareText(Found.Name, 'PathweftShell-x64.dll') <> 0) and
           (CompareText(Found.Name, 'PathweftShell-x86.dll') <> 0) and not IsAsideName(Found.Name) then
          RetireFile(AddBackslash(Directory) + Found.Name);
      until not FindNext(Found);
    finally
      FindClose(Found);
    end;
end;

{ After a failed update: the old files get their names back. }
procedure RestoreAside;
var
  I, Restored: Integer;
begin
  if (AsideNames = nil) or FilesInstalled then Exit;
  Restored := 0;
  for I := AsideNames.Count - 1 downto 0 do begin
    if not FileExists(AsideCopies[I]) then Continue;
    { setup's rollback has deleted the new file already, unless something holds it }
    RetireFile(AsideNames[I]);
    if RenameFile(AsideCopies[I], AsideNames[I]) then
      Restored := Restored + 1
    else
      Log('The previous file could not be put back: ' + AsideNames[I]);
  end;
  Log(Format('The update did not finish; %d of %d previous files were put back.', [Restored, AsideNames.Count]));
  AsideNames.Clear;
  AsideCopies.Clear;
end;

{ After a failed update: a service this setup stopped runs again. }
procedure RestartService(var Stopped: Boolean; const Executable: String);
var
  Code: Integer;
  Path: String;
begin
  if not Stopped then Exit;
  Stopped := False;
  Path := ExpandConstant('{app}\services\') + Executable;
  if FileExists(Path) and Exec(Path, 'install', ExtractFileDir(Path), SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0) then
    Log('Started again after the failed update: ' + Executable)
  else
    Log('Could not be started again after the failed update: ' + Executable);
end;

procedure UndoFailedUpdate;
begin
  RestoreAside;
  RestartService(IndexStopped, 'file_index\pathweft-indexd.exe');
  RestartService(NetworkStopped, 'network\pathweft-netd.exe');
  RestartService(HardwareStopped, 'hardware\pathweft-hardwared.exe');
end;

{ A service that was just stopped keeps its program in use for a moment, and the uninstaller tries each file once: these
  are tried again for up to two seconds, then their folders, which stay when something else is in them. }
procedure DeleteStoppedServices;
var
  Programs: array[0..3] of String;
  I, Tries: Integer;
  Path: String;
begin
  Programs[0] := 'downloads\pathweft-downloadd.exe';
  Programs[1] := 'file_index\pathweft-indexd.exe';
  Programs[2] := 'network\pathweft-netd.exe';
  Programs[3] := 'hardware\pathweft-hardwared.exe';
  for I := 0 to 3 do begin
    Path := ExpandConstant('{app}\services\') + Programs[I];
    Tries := 0;
    while FileExists(Path) and not DeleteFile(Path) and (Tries < 20) do begin
      Sleep(100);
      Tries := Tries + 1;
    end;
    if FileExists(Path) then Log('Still in use, not deleted: ' + Path);
    RemoveDir(ExtractFileDir(Path));
  end;
  RemoveDir(ExpandConstant('{app}\services'));
  RemoveDir(ExpandConstant('{app}'));
end;
