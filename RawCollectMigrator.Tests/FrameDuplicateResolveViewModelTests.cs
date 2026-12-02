using RawCollectMigrator.Features.DbToDb.Models;
using System.IO;
using RawCollectMigrator.Features.DbToDb.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;
using Xunit;

namespace RawCollectMigrator.Tests;

public sealed class FrameDuplicateResolveViewModelTests
{
    private static FrameDuplicateCandidate[] Candidates() =>
    [new("group", "fingerprint", 1, 7, new DateTime(2020,1,1), 1, "", Enumerable.Repeat((float?)1,32).ToArray()),
     new("group", "fingerprint", 2, 7, new DateTime(2020,1,2), 1, "", Enumerable.Repeat((float?)1,32).ToArray())];

    [Fact]
    public void Opening_a_review_does_not_choose_separate_or_duplicate()
    {
        var vm = new FrameDuplicateResolveViewModel(Candidates(), new Dictionary<string,FrameDuplicateDecision>(), _ => throw new InvalidOperationException("저장 금지"), new Dialogs());
        Assert.All(vm.Rows, r => Assert.Equal("", r.Action));
        Assert.Null(vm.Result);
        Assert.Contains("미결 2행", vm.Summary);
    }

    [Fact]
    public void Duplicate_cannot_be_saved_until_its_root_is_explicitly_accepted()
    {
        int saves=0; var dialogs=new Dialogs();
        var vm=new FrameDuplicateResolveViewModel(Candidates(),new Dictionary<string,FrameDuplicateDecision>(),_=>saves++,dialogs);
        vm.Rows[1].Action=FrameDuplicateDecision.Duplicate;
        vm.Rows[1].CanonicalSourcePk=1;
        vm.SaveCommand.Execute(null);
        Assert.Equal(0,saves); Assert.Equal(1,dialogs.Warnings); Assert.Null(vm.Result);
        vm.Rows[0].Action=FrameDuplicateDecision.Separate;
        vm.SaveCommand.Execute(null);
        Assert.Equal(1,saves);
        Assert.Equal(1,vm.Result!["TR_FRAME|2"].CanonicalSourcePk);
    }

    [Fact]
    public void Cancel_does_not_persist_a_partial_choice()
    {
        int saves=0;
        var vm=new FrameDuplicateResolveViewModel(Candidates(),new Dictionary<string,FrameDuplicateDecision>(),_=>saves++,new Dialogs());
        vm.Rows[0].Action=FrameDuplicateDecision.Separate;
        vm.CancelCommand.Execute(null);
        Assert.Equal(0,saves); Assert.Null(vm.Result);
    }

    [Fact]
    public void Returning_to_separate_clears_the_previous_canonical_id()
    {
        var vm=new FrameDuplicateResolveViewModel(Candidates(),new Dictionary<string,FrameDuplicateDecision>(),_=>{},new Dialogs());
        vm.Rows[1].Action=FrameDuplicateDecision.Duplicate;
        vm.Rows[1].CanonicalSourcePk=1;
        vm.Rows[1].Action=FrameDuplicateDecision.Separate;
        Assert.Null(vm.Rows[1].CanonicalSourcePk);
    }

    [Fact]
    public void Failed_save_does_not_return_an_approved_result()
    {
        var dialogs=new Dialogs();
        var vm=new FrameDuplicateResolveViewModel(Candidates(),new Dictionary<string,FrameDuplicateDecision>(),_=>throw new IOException("쓰기 실패"),dialogs);
        vm.Rows[0].Action=FrameDuplicateDecision.Separate;
        vm.SaveCommand.Execute(null);
        Assert.Equal(1,dialogs.Errors); Assert.Null(vm.Result);
    }

    [Fact]
    public void Stale_snapshot_choices_return_to_pending()
    {
        var saved=new Dictionary<string,FrameDuplicateDecision>{["TR_FRAME|1"]=new(FrameDuplicateDecision.Separate,"old")};
        var vm=new FrameDuplicateResolveViewModel(Candidates(),saved,_=>{},new Dialogs());
        Assert.All(vm.Rows,r=>Assert.Equal("",r.Action));
    }

    private sealed class Dialogs : IDialogService
    {
        public int Warnings,Errors;
        public void ShowInfo(string message,string title){}
        public void ShowWarning(string message,string title)=>Warnings++;
        public void ShowError(string message,string title)=>Errors++;
        public bool Confirm(string message,string title,bool warning=false)=>true;
        public bool ConfirmOkCancel(string message,string title,bool warning=true)=>true;
        public void OpenFolder(string path,string title){}
        public string? PickFolder(string title,string? initialDirectory=null)=>null;
        public string? PickOpenFile(string title,string filter,string? initialDirectory=null,string? fileName=null)=>null;
        public string? PickSaveFile(string title,string filter,string defaultFileName,string? initialDirectory=null)=>null;
    }
}
